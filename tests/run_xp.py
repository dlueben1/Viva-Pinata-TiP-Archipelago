"""Integration checks against an installed AP core and the built APWorld.

Run with the Python version matching the installation (currently 3.13):
  py -3.13 tests/run_xp.py --archipelago C:/ProgramData/Archipelago

The namespace bootstrap loads only TiP, avoiding unrelated installed APWorlds.
No CollectionState, Rule Builder, event sweep, or fill implementation is mocked.
"""

import argparse
import csv
import hashlib
import json
import sys
import types
import unittest
from collections import Counter
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--archipelago", type=Path, required=True)
args, test_args = parser.parse_known_args()
ap = args.archipelago.resolve()
archive = ROOT / "dist/vp_tip.apworld"
if (ap / "lib/library.zip").exists():
    sys.path[:0] = [str(ap / "lib/library.zip"), str(ap / "lib")]
    world_paths = [str(ap / "lib/library.zip/worlds"), str(ap / "lib/worlds")]
else:
    sys.path.insert(0, str(ap))
    world_paths = [str(ap / "worlds")]
sys.path.insert(0, str(archive))
worlds = types.ModuleType("worlds")
worlds.__path__ = [*world_paths, str(archive)]
sys.modules["worlds"] = worlds

from BaseClasses import CollectionState, ItemClassification
from BaseClasses import MultiWorld
from Fill import distribute_items_restrictive
from rule_builder.cached_world import CachedRuleBuilderWorld
from rule_builder.rules import Has, Rule
from worlds.vp_tip import data
from worlds.vp_tip.items import TIPItem, all_items
from worlds.vp_tip.locations import award_locations, award_location_names, plant_award_locations, plant_seed_names
from worlds.vp_tip.logic.events.event_fertilizer import FERTILIZERS, compatible_fertilizer
from worlds.vp_tip.logic.events.event_xp import MODELED_XP_TOTAL, xp_coverage
from worlds.vp_tip.logic.xp import XP, GardenerLevel, collected_xp, xp_for_level
from worlds.vp_tip.options import TIPOptions, Goals
from worlds.vp_tip.world import TIPWorld


def make_world(goal=20, seed=1, items=True):
    mw = MultiWorld(1)
    mw.game[1] = TIPWorld.game
    mw.player_name = {1: "XP integration"}
    mw.set_seed(seed)
    world = TIPWorld(mw, 1)
    mw.worlds[1] = world
    world.options = TIPOptions(**{
        name: option.from_any(option.default)
        for name, option in TIPOptions.type_hints.items()
    })
    world.options.goals = Goals({"reach_gardener_level": goal})
    world.generate_early()
    world.create_regions()
    world.set_rules()
    if items:
        world.create_items()
    mw.state = CollectionState(mw)
    return world, mw.state


def give(state, name, count=1):
    for _ in range(count):
        state.collect(TIPItem(name, ItemClassification.progression, None, 1), prevent_sweep=True)


def give_xp(state, amount):
    if amount < 0 or amount % 2:
        raise ValueError("Native XP denominations can represent only nonnegative even totals")
    for value in (100, 64, 32, 16, 8, 4, 2):
        count, amount = divmod(amount, value)
        give(state, f"{value} XP", count)


class XPIntegration(unittest.TestCase):
    def setUp(self):
        self.world, self.state = make_world()

    def test_catalog_reconciliation(self):
        rows = list(xp_coverage())
        self.assertEqual(len(rows), 882)
        self.assertEqual(sum(r["xp"] for r in rows), 11046)
        self.assertEqual(Counter(r["status"] for r in rows),
                         {"modeled": 837, "zero XP": 41, "excluded: legendary": 4})
        for prefix, count, total in [("animal_", 723, 9564), ("growth", 47, 578), ("fert", 67, 576)]:
            group = [r for r in rows if r["status"] == "modeled" and (
                r["activity"].startswith(prefix) if prefix == "animal_" else
                "_grow_" in r["activity"] if prefix == "growth" else "_catalyse" in r["activity"])]
            self.assertEqual((len(group), sum(r["xp"] for r in group)), (count, total))
        self.assertEqual(MODELED_XP_TOTAL, 10718)
        with (ROOT / "docs/xp-coverage.csv").open(encoding="utf-8", newline="") as f:
            audit = list(csv.DictReader(f))
        self.assertEqual(audit, [{k: str(v) for k, v in row.items()} for row in rows])

    def test_unique_hidden_locked_events_and_item_slots(self):
        locations = self.world.get_locations()
        self.assertEqual(len({l.name for l in locations}), len(locations))
        events = [l for l in locations if l.name.startswith("XP - ")]
        self.assertEqual(len(events), 837)
        for location in events:
            self.assertIsNone(location.address)
            self.assertIsNone(location.item.code)
            self.assertTrue(location.locked)
            self.assertFalse(location.show_in_spoiler)
        self.assertEqual(len(self.world.multiworld.itempool), 837 + 19)
        self.assertFalse(any(i.name.endswith(" XP") for i in self.world.multiworld.itempool))

    def test_network_location_ids_unchanged(self):
        # Snapshot of the original location generator, before XP integration.
        animal_locations = {name: code for name, code in award_locations.items()
                            if name not in plant_award_locations}
        digest = hashlib.sha256(json.dumps(sorted(animal_locations.items())).encode()).hexdigest()
        self.assertEqual(len(animal_locations), 723)
        self.assertEqual(digest, "cf1bd48a7bb7a2b1672ada8a76baf591573e799b119fb6f1d10fcf7e5f86b1d2")
        # Snapshot the 114 additional plant checks, including their network IDs.
        plant_locations = {name: award_locations[name] for name in plant_award_locations}
        plant_digest = hashlib.sha256(json.dumps(sorted(plant_locations.items())).encode()).hexdigest()
        self.assertEqual(len(plant_locations), 114)
        self.assertEqual(plant_digest, "1b9d0f51b1cf4b6c96c2c685bf921210b605e31834e12a2d716a60622abb5fca")
        self.assertEqual(len(award_locations), 837)
        self.assertEqual(len(set(award_locations.values())), 837)
        item_digest = hashlib.sha256(json.dumps(sorted(
            (name, row.code, int(row.classification)) for name, row in all_items.items()
        )).encode()).hexdigest()
        self.assertEqual(item_digest, "8a9a9dd3186d76bc41476437b5391156c5664ad17657f8ceec934fd26076d5b0")

    def test_sweep_does_not_duplicate_xp(self):
        self.state.sweep_for_advancements()
        before = collected_xp(self.state, 1)
        self.assertGreater(before, 0)
        for _ in range(4):
            self.state.sweep_for_advancements()
        self.assertEqual(collected_xp(self.state, 1), before)

    def test_inaccessible_pinata_and_seed_receipt(self):
        location = self.world.get_location("XP - Bunnycomb (Visit)")
        self.state.sweep_for_advancements()
        self.assertNotIn(location, self.state.advancements)
        self.assertFalse(location.can_reach(self.state))
        give(self.state, "Carrot Seeds")
        self.state.sweep_for_advancements()
        self.assertIn(location, self.state.advancements)
        self.assertIn(self.world.get_location("XP - Carrot (Grown)"), self.state.advancements)

    def test_accessory_receipt(self):
        location = self.world.get_location("XP - Roario (Romance)")
        # Isolate this award's real rule from unrelated high-level food chains.
        from rule_builder.rules import True_
        self.world.set_rule(self.world.get_location("Roario (Resident)"), True_())
        give(self.state, "Roario Home Blueprints")
        self.assertFalse(location.can_reach(self.state))
        give(self.state, "Crown")
        self.state.sweep_for_advancements()
        self.assertIn(location, self.state.advancements)

    def test_all_native_threshold_boundaries(self):
        for level in range(2, 197):
            threshold = xp_for_level(level)
            rule = GardenerLevel(level).resolve(self.world)
            # Native awards are all even: these are the adjacent attainable totals.
            for delta, expected in [(-2, False), (0, True), (2, True)]:
                with self.subTest(level=level, delta=delta):
                    state = CollectionState(self.world.multiworld)
                    give_xp(state, threshold + delta)
                    self.assertEqual(rule(state), expected)
            state = CollectionState(self.world.multiworld)
            give_xp(state, threshold)
            self.assertFalse(XP(threshold + 1).resolve(self.world)(state))
        self.assertEqual([xp_for_level(n) for n in (1, 2, 3, 191, 196)], [0, 24, 36, 10212, 10992])

    def test_mixed_denominations_composition_and_serialization(self):
        for name in ("2 XP", "4 XP", "8 XP", "16 XP", "32 XP", "64 XP", "100 XP"):
            give(self.state, name, 2)
        self.assertEqual(collected_xp(self.state, 1), 452)
        self.assertTrue(XP(452).resolve(self.world)(self.state))
        self.assertFalse(XP(453).resolve(self.world)(self.state))
        rule = XP(452) & Has("Carrot Seeds")
        resolved = self.world.rule_from_dict(rule.to_dict()).resolve(self.world)
        self.assertFalse(resolved(self.state))
        give(self.state, "Carrot Seeds")
        self.assertTrue(resolved(self.state))
        self.assertEqual(set(XP(1).resolve(self.world).item_dependencies()),
                         {f"{n} XP" for n in (2, 4, 8, 16, 32, 64, 100)})

    def test_vanilla_capabilities_unlock_and_continue_sweeping(self):
        give(self.state, "Water Lily Seeds")
        event = self.world.get_location("XP - Water Lily (Grown)")
        give_xp(self.state, xp_for_level(7))
        self.state.sweep_for_advancements()
        self.assertTrue(self.state.has("Bart the Tinkerer", 1))
        self.assertTrue(self.state.has("Ponds", 1))
        self.assertIn(event, self.state.advancements)
        self.assertTrue(self.state.has("Orange Fertilizer", 1))
        give_xp(self.state, xp_for_level(16))
        self.state.sweep_for_advancements()
        for name in ("Long Grass", "Weedlings", "Watchlings"):
            self.assertTrue(self.state.has(name, 1), name)

    def test_award_unlocks_tool_unlocks_further_award(self):
        give_xp(self.state, xp_for_level(7) - 2)
        give(self.state, "Carrot Seeds")
        give(self.state, "Water Lily Seeds")
        self.assertFalse(self.world.get_location("Able to Dig Water").can_reach(self.state))
        self.assertFalse(self.world.get_location("XP - Water Lily (Grown)").can_reach(self.state))
        names = ["Carrot (Grown)", "XP - Carrot (Grown)", "Unlock Bart", "Able to Dig Water",
                 "Water Lily (Grown)", "XP - Water Lily (Grown)"]
        self.state.sweep_for_advancements(locations=[self.world.get_location(n) for n in names])
        self.assertTrue(self.state.has("Ponds", 1))
        self.assertTrue(self.state.has("Bart the Tinkerer", 1))
        self.assertIn(self.world.get_location("XP - Water Lily (Grown)"), self.state.advancements)
        self.assertGreater(collected_xp(self.state, 1), xp_for_level(7))

    def test_tree_awards_keep_individual_xp_and_identity(self):
        for name in ("Apple Seeds", "Orange Fertilizer", "Red Fertilizer"):
            give(self.state, name)
        locations = [l for l in self.world.get_locations()
                     if l.name.startswith(("Apple (", "XP - Apple ("))]
        self.state.sweep_for_advancements(locations=locations)
        self.assertEqual(collected_xp(self.state, 1), 16)
        self.assertEqual(Counter(l.item.name for l in locations if l.name.startswith("XP - ")),
                         {"8 XP": 1, "2 XP": 2, "4 XP": 1})
        self.state.sweep_for_advancements(locations=locations)
        self.assertEqual(collected_xp(self.state, 1), 16)

    def test_cached_composite_invalidates_on_collect_and_remove(self):
        mw = MultiWorld(1)
        cached = CachedRuleBuilderWorld(mw, 1)
        mw.worlds[1] = cached
        state = CollectionState(mw)
        rule = (XP(100) & Has("Carrot Seeds")).resolve(cached)
        cached.register_rule_dependencies(rule)
        self.assertFalse(rule(state))
        item = TIPItem("100 XP", ItemClassification.progression, None, 1)
        state.collect(item, prevent_sweep=True)
        self.assertFalse(rule(state))
        give(state, "Carrot Seeds")
        self.assertTrue(rule(state))
        state.remove(item)
        self.assertFalse(rule(state))

    def test_circular_xp_cannot_pay_its_prerequisite(self):
        garden = self.world.get_region("Garden")
        garden.add_event("Circular XP", "100 XP", rule=XP(100), item_type=TIPItem)
        state = CollectionState(self.world.multiworld)
        state.sweep_for_advancements(locations=[self.world.get_location("Circular XP")])
        self.assertEqual(collected_xp(state, 1), 0)
        self.assertFalse(XP(100).resolve(self.world)(state))

    def test_fertilizer_levels_and_alternatives(self):
        self.assertEqual({n: level for n, level in FERTILIZERS.values()}, {
            "Orange Fertilizer": 6, "Purple Fertilizer": 6, "Blue Fertilizer": 7,
            "Red Fertilizer": 9, "Yellow Fertilizer": 9, "Brown Fertilizer": 10,
            "Green Fertilizer": 14, "Special Mix Fertilizer": 20,
        })
        rule = compatible_fertilizer("apple").resolve(self.world)
        give(self.state, "Blue Fertilizer")
        give(self.state, "Orange Fertilizer")
        self.assertFalse(rule(self.state))
        give(self.state, "Red Fertilizer")
        self.assertTrue(rule(self.state))
        for alternative in ("Special Mix Fertilizer", "Cocoadile Tears"):
            state = CollectionState(self.world.multiworld)
            give(state, alternative)
            if alternative != "Cocoadile Tears":
                self.assertFalse(rule(state))  # Bag admission
                give(state, "Orange Fertilizer")
            self.assertTrue(rule(state))

    def test_low_goal_can_evaluate_high_level_species(self):
        world, state = make_world(goal=2)
        self.assertNotIn("Reach Gardener Level 38", {l.name for l in world.get_locations()})
        for location in world.get_locations():
            location.can_reach(state)

    def test_all_rule_identifiers_exist(self):
        locations = self.world.get_locations()
        names = set(self.world.item_name_to_id) | {l.item.name for l in locations if l.item}
        location_names = {l.name for l in locations}
        for location in locations:
            rule = location.access_rule
            if isinstance(rule, Rule.Resolved):
                self.assertFalse(set(rule.item_dependencies()) - names, location.name)
                self.assertFalse(set(rule.location_dependencies()) - location_names, location.name)
        self.assertTrue(set(plant_seed_names.values()) <= names)

    def test_impossible_goals_rejected_without_lowering(self):
        for level in (195, 196):
            with self.assertRaisesRegex(ValueError, "modeled award catalog"):
                make_world(goal=level)

    def test_full_inventory_reaches_catalog_total_and_level_194(self):
        world, state = make_world(goal=194)
        for item in world.multiworld.itempool:
            state.collect(item, prevent_sweep=True)
        state.sweep_for_advancements()
        self.assertEqual(collected_xp(state, 1), MODELED_XP_TOTAL)
        self.assertTrue(world.multiworld.has_beaten_game(state))

    def test_generation_fill_and_playthrough(self):
        for goal in (2, 20, 30):
            for seed in (1, 7, 42):
                with self.subTest(goal=goal, seed=seed):
                    world, state = make_world(goal=goal, seed=seed)
                    mw = world.multiworld
                    distribute_items_restrictive(mw)
                    self.assertFalse(mw.get_unfilled_locations())
                    # Follow actual filled locations in spheres to the fixed point.
                    remaining = {l for l in mw.get_filled_locations() if l.address is not None}
                    while remaining:
                        state.sweep_for_advancements()
                        sphere = {l for l in remaining if l.can_reach(state)}
                        if not sphere:
                            break
                        for location in sphere:
                            state.collect(location.item, prevent_sweep=True, location=location)
                        remaining -= sphere
                    self.assertTrue(mw.has_beaten_game(state))
                    state.sweep_for_advancements()
                    self.assertEqual(collected_xp(state, 1), MODELED_XP_TOTAL)
                    print(f"Generation passed: goal={goal}, seed={seed}, "
                          f"XP={collected_xp(state, 1)}, remaining={len(remaining)}", flush=True)


if __name__ == "__main__":
    unittest.main(argv=[sys.argv[0], *test_args])
