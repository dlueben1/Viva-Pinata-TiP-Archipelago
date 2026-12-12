"""Integration checks against an installed AP core and the built APWorld.

Run with the Python version matching the installation (currently 3.13):
  py -3.13 tests/run_xp.py --archipelago C:/ProgramData/Archipelago

The namespace bootstrap loads only TiP, avoiding unrelated installed APWorlds.
No CollectionState, Rule Builder, event sweep, or fill implementation is mocked.
"""

import argparse
import csv
import hashlib
import importlib.util
import json
import sys
import types
import unittest
import zipfile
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
    # Frozen Windows AP stores this submodule as a dotted filename beside library.zip.
    for suffix in importlib.machinery.EXTENSION_SUFFIXES:
        extension = ap / "lib" / ("bsdiff4.core" + suffix)
        if extension.exists():
            spec = importlib.util.spec_from_file_location("bsdiff4.core", extension)
            module = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(module)
            sys.modules["bsdiff4.core"] = module
            break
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
from worlds.vp_tip.logic.helpers import StartedWith
from worlds.vp_tip.logic.xp import XP, GardenerLevel, collected_xp, xp_for_level
from worlds.vp_tip.options import TIPOptions, Goals, ProfessorPester, StartingPinata
from worlds.vp_tip.world import TIPWorld


def make_world(goal=20, seed=1, items=True, pester="disable", starter="random-vanilla", slot_data=None,
               tutorial=False, inventory=None):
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
    world.options.professor_pester = ProfessorPester.from_any(pester)
    world.options.starting_pinata = StartingPinata.from_any(starter)
    world.options.tutorial = TIPOptions.type_hints["tutorial"].from_any(tutorial)
    world.options.start_inventory.value = dict(inventory or {})
    if slot_data is not None:
        mw.generation_is_fake = True
        mw.re_gen_passthrough = {world.game: TIPWorld.interpret_slot_data(slot_data)}
    mw.state = CollectionState(mw)
    world.generate_early()
    for name, count in world.options.start_inventory.value.items():
        for _ in range(count):
            mw.push_precollected(world.create_item(name))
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
        serialized = [{k: str(v) for k, v in row.items()} for row in rows]
        # Preserve the complete old audit comparison without making public tests
        # depend on intentionally private documentation.
        self.assertEqual(hashlib.sha256(json.dumps(serialized, sort_keys=True, separators=(",", ":")).encode()).hexdigest(),
                         "f95c91bf4d202901f3a5fdf8f7eb4bc47314b4b102849a570ea555a4596bf05f")
        private_audit = ROOT / ".research/docs/xp-coverage.csv"
        if private_audit.exists():
            with private_audit.open(encoding="utf-8", newline="") as f:
                self.assertEqual(list(csv.DictReader(f)), serialized)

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
            if name != "Scare Away Prof. Pester"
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


class StarterIntegration(unittest.TestCase):
    tags = {"raisant": 3, "pretztail": 43, "lickatoad": 44,
            "syrupent": 54, "fudgehog": 58, "bunnycomb": 96}

    def test_yaml_and_resolution(self):
        self.assertEqual(StartingPinata.from_any(StartingPinata.default).current_key, "random-vanilla")
        self.assertEqual(set(StartingPinata.options), {"none", "random-vanilla", *self.tags})
        from unittest.mock import patch
        with patch("Options.random.choice", return_value=StartingPinata.option_none) as roll:
            self.assertEqual(StartingPinata.from_any("random").current_key, "none")
            roll.assert_called_once()
        for invalid in ("dragonache", "sour", "choclodocus", "unknown", None, False, 100):
            with self.assertRaises(KeyError):
                StartingPinata.from_any(invalid)
        # Compare to a single uniform draw from the actual seeded player RNG.
        seen = set()
        for seed in range(32):
            mw = MultiWorld(1)
            mw.set_seed(seed)
            world = TIPWorld(mw, 1)
            world.options = TIPOptions(**{name: opt.from_any(opt.default)
                                          for name, opt in TIPOptions.type_hints.items()})
            world.options.starting_pinata = StartingPinata.from_any("random-vanilla")
            before = world.random.getstate()
            expected = world.random.choice(tuple(self.tags))
            after = world.random.getstate()
            world.random.setstate(before)
            world.generate_early()
            world.generate_early()
            self.assertEqual(world.resolved_starting_pinata, expected)
            self.assertEqual(world.random.getstate(), after)
            seen.add(expected)
        self.assertEqual(seen, set(self.tags))
        self.assertEqual(make_world(seed=42)[0].fill_slot_data(), make_world(seed=42)[0].fill_slot_data())

    def check_output(self, world):
        directory = ROOT / "dist/patch-fixtures"
        directory.mkdir(parents=True, exist_ok=True)
        world.generate_output(str(directory))
        path = directory / (world.multiworld.get_out_file_name_base(world.player) + ".aptip")
        with zipfile.ZipFile(path) as archive:
            session = json.loads(archive.read("session.json"))
        self.assertEqual(session["slot"], world.multiworld.get_player_name(world.player))
        self.assertEqual(session["configuration"], {k: v for k, v in world.fill_slot_data().items()
                                                    if k in ("starting_pinata", "professor_pester", "tutorial",
                                                             "tutorial_start_items")})

    def test_tracker_round_trip(self):
        self.assertTrue(TIPWorld.ut_can_gen_without_yaml)
        for i, starter in enumerate(("none", *self.tags, "random-vanilla", "random-vanilla")):
            with self.subTest(starter=starter, seed=i):
                original, _ = make_world((0, 2, 194)[i % 3], i, starter=starter, pester=i % 3)
                slot = json.loads(json.dumps(original.fill_slot_data()))
                tracker, _ = make_world(seed=100, slot_data=slot)
                self.assertEqual(tracker.fill_slot_data(), slot)
                self.assertEqual(tracker.resolved_starting_pinata, original.resolved_starting_pinata)
                self.assertEqual([(l.name, l.address) for l in original.multiworld.get_locations()],
                                 [(l.name, l.address) for l in tracker.multiworld.get_locations()])
                self.assertEqual(Counter(i.name for i in original.multiworld.itempool),
                                 Counter(i.name for i in tracker.multiworld.itempool))

    def test_tracker_version(self):
        from unittest.mock import patch

        tracker = types.ModuleType("worlds.tracker")
        tracker.UT_VERSION = "v0.2.26"
        with patch.dict(sys.modules, {"worlds.tracker": tracker}):
            slot = make_world()[0].fill_slot_data()
            with self.assertRaisesRegex(RuntimeError, "v0.3.9.*v0.2.26.*tracker.apworld"):
                make_world(slot_data=slot)

            class TrackerException(Exception):
                def __init__(self, *, message):
                    super().__init__(message)

            tracker.TrackerException = TrackerException
            tracker.UT_VERSION = "v0.3.8"
            tracker.UT_VERSION_TUPLE = (0, 3, 8)
            with self.assertRaisesRegex(TrackerException, "v0.3.9.*v0.3.8"):
                make_world(slot_data=slot)
            for version in ((0, 3, 9), (0, 3, 10), (0, 4, 0)):
                tracker.UT_VERSION_TUPLE = version
                make_world(slot_data=slot)

    def test_tracker_legacy_and_invalid_slots(self):
        slot = make_world(seed=42)[0].fill_slot_data()
        del slot["starting_pinata_option"]
        tracker, _ = make_world(slot_data=slot)
        self.assertEqual(tracker.resolved_starting_pinata, slot["starting_pinata"]["species"])
        for key in slot:
            with self.assertRaises(ValueError):
                make_world(slot_data={k: v for k, v in slot.items() if k != key})
        for invalid in ({}, dict(slot, starting_pinata_option=StartingPinata.option_none),
                        dict(slot, starting_pinata={"species": "raisant", "tag": 96})):
            with self.assertRaises(ValueError):
                make_world(slot_data=invalid)

    def test_all_choices_fill_and_reachability(self):
        for option in ("none", "random-vanilla", *self.tags):
            with self.subTest(option=option):
                world, state = make_world(starter=option)
                mw = world.multiworld
                species = world.resolved_starting_pinata
                if option != "random-vanilla":
                    self.assertEqual(species, option)
                self.assertEqual(world.fill_slot_data()["starting_pinata"],
                                 {"species": species, "tag": self.tags.get(species)})
                # Pre-starter catalog, classifications and full level-20 pool.
                entries = [sorted((n, i.code, i.classification.value) for n, i in all_items.items()),
                           sorted(world.location_name_to_id.items()),
                           sorted((i.name, i.code, i.classification.value) for i in mw.itempool)]
                self.assertEqual(hashlib.sha256(json.dumps(entries, separators=(",", ":")).encode()).hexdigest(),
                                 "c396b60852ab1a8e0a6b47bee3da5d220eed47099bd9bb60decda69e64ad0aa5")
                distribute_items_restrictive(mw)
                self.assertFalse(mw.get_unfilled_locations())
                remaining = {loc for loc in mw.get_filled_locations() if loc.address is not None}
                while remaining:
                    state.sweep_for_advancements()
                    sphere = {loc for loc in remaining if loc.can_reach(state)}
                    if not sphere:
                        break
                    for loc in sphere:
                        state.collect(loc.item, prevent_sweep=True, location=loc)
                    remaining -= sphere
                state.sweep_for_advancements()
                self.assertTrue(mw.has_beaten_game(state))
                self.assertEqual(collected_xp(state, 1), MODELED_XP_TOTAL)
                self.assertFalse(remaining)
                self.check_output(world)
                self.assertEqual(world.resolved_starting_pinata, species)

    def test_slot_isolation(self):
        mw = MultiWorld(2)
        mw.set_seed(17)
        mw.player_name = {1: "Full Pen", 2: "Empty Pen"}
        for player, option in enumerate(("pretztail", "none"), 1):
            mw.game[player] = TIPWorld.game
            world = mw.worlds[player] = TIPWorld(mw, player)
            world.options = TIPOptions(**{name: opt.from_any(opt.default)
                                          for name, opt in TIPOptions.type_hints.items()})
            world.options.starting_pinata = StartingPinata.from_any(option)
            world.generate_early()
        for player, option in enumerate(("pretztail", "none"), 1):
            world = mw.worlds[player]
            self.assertEqual(world.fill_slot_data()["starting_pinata"]["species"], option)
            self.check_output(world)


class TutorialIntegration(unittest.TestCase):
    required = {"Bispotti Home Blueprints": 103, "Daisy Seeds": 412, "Poppy Seeds": 430}

    def test_policy_and_legacy(self):
        import yaml
        from worlds.vp_tip.patch import normalize_configuration
        option = TIPOptions.type_hints["tutorial"]
        self.assertEqual(option.default, 0)
        for value in ("false", "true", "off", "on"):
            parsed = yaml.safe_load(f"tutorial: {value}")["tutorial"]
            self.assertEqual(option.from_any(parsed).value, int(parsed))
        slot = make_world()[0].fill_slot_data()
        self.assertIs(slot.pop("tutorial"), False)
        self.assertEqual(slot.pop("tutorial_start_items"), [])
        legacy, _ = make_world(slot_data=slot)
        self.assertIsNone(legacy.tutorial_enabled)
        self.assertEqual(legacy.fill_slot_data(), slot)
        for config in ({"tutorial": False}, {"tutorial_start_items": []},
                       {"tutorial": 1, "tutorial_start_items": []},
                       {"tutorial": True, "tutorial_start_items": [103, 412]},
                       {"tutorial": False, "tutorial_start_items": [412, 412]},
                       {"tutorial": False, "tutorial_start_items": [321]}):
            with self.assertRaises(ValueError):
                normalize_configuration(config)

    def test_precollect_and_fill(self):
        for enabled in (False, True):
            world, state = make_world(tutorial=enabled, inventory={"Daisy Seeds": 2})
            mw = world.multiworld
            expected = self.required if enabled else {"Daisy Seeds": 412}
            self.assertEqual(Counter(i.name for i in mw.precollected_items[1]), Counter(expected.keys()))
            self.assertEqual(world.fill_slot_data()["tutorial_start_items"], sorted(expected.values()))
            self.assertEqual(len(mw.itempool), len(mw.get_unfilled_locations(1)))
            pool = Counter(i.name for i in mw.itempool)
            for name in self.required:
                self.assertEqual(pool[name], int(name not in expected))
                self.assertEqual(state.count(name, 1), int(name in expected))
            self.assertEqual(pool["500 Coins"], (pool["10 Coins"] + pool["500 Coins"]) // 10)
            distribute_items_restrictive(mw)
            self.assertFalse(mw.get_unfilled_locations())
            self.assertFalse(any(loc.item.name in expected for loc in mw.get_filled_locations()))
            self.assertTrue(mw.can_beat_game())

    def test_opening(self):
        for enabled in (False, True):
            for starter in ("random-vanilla", "none", *StarterIntegration.tags):
                with self.subTest(tutorial=enabled, starter=starter):
                    world, state = make_world(tutorial=enabled, starter=starter)
                    slot = world.fill_slot_data()
                    self.assertIs(slot["tutorial"], enabled)
                    self.assertEqual(slot["tutorial_start_items"], [103, 412, 430] if enabled else [])
                    self.assertEqual(slot, make_world(slot_data=slot)[0].fill_slot_data())
                    state.sweep_for_advancements()
                    awards = {loc.name for loc in world.get_locations()
                              if loc.name in award_locations and loc.can_reach(state)}
                    xp = collected_xp(state, 1)
                    self.assertEqual((len(awards), xp), (25, 80) if enabled else (10, 30))
                    self.assertEqual("Bispotti (Romance)" in awards, enabled)
                    self.assertFalse(any("Sent to Party" in name or "Bonus Growth" in name for name in awards))
                    self.assertEqual(max(n for n in range(2, 21)
                                         if state.can_reach_location(f"Reach Gardener Level {n}", 1)),
                                     6 if enabled else 2)


class StarterLogicIntegration(unittest.TestCase):
    variant_items = {
        "Raisant": "Sunflower Seeds", "Pretztail": "Water Lily Flower",
        "Lickatoad": "Gooseberry Seeds", "Syrupent": "Bluebell Seeds",
        "Fudgehog": "Bluebell Seeds", "Bunnycomb": "Gooseberry Seeds",
    }

    def test_no_starter_keeps_reachability_unchanged(self):
        original, normal = make_world(starter="none")
        tracker, alternative = make_world(slot_data=original.fill_slot_data())
        alternative.collect(tracker.create_item(tracker.glitches_item_name), prevent_sweep=True)
        for state in (normal, alternative):
            for item in ("Gooseberry Seeds", "Radish Seeds", "Bunnycomb Home Blueprints"):
                give(state, item)
        for amount in (0, 120):
            for state in (normal, alternative):
                give_xp(state, amount)
                state.sweep_for_advancements()
            self.assertEqual({loc.name for loc in original.get_locations() if loc.can_reach(normal)},
                             {loc.name for loc in tracker.get_locations() if loc.can_reach(alternative)})
            self.assertEqual(collected_xp(normal, 1), collected_xp(alternative, 1))

    def test_starter_gate_and_variant(self):
        for choice in ("none", "random-vanilla", *StarterIntegration.tags):
            original, normal = make_world(starter=choice)
            world, tracker = make_world(slot_data=json.loads(json.dumps(original.fill_slot_data())))
            species = original.resolved_starting_pinata.capitalize()
            with self.subTest(choice=choice, species=species):
                alternative = tracker.copy()
                alternative.collect(world.create_item(world.glitches_item_name), prevent_sweep=True)
                for name in self.variant_items:
                    self.assertEqual(StartedWith(name).resolve(world)(alternative), name == species)
                for current, state in ((original, normal), (world, tracker)):
                    give_xp(state, 118)
                    unlock = current.get_location("Unlock Gretchen")
                    state.sweep_for_advancements(locations=[unlock])
                    self.assertFalse(state.has("Gretchen Fetchem", 1))
                    self.assertFalse(StartedWith(species).resolve(current)(state))
                    give_xp(state, 2)
                    self.assertFalse(StartedWith(species).resolve(current)(state))
                    state.sweep_for_advancements(locations=[unlock])
                    self.assertTrue(state.has("Gretchen Fetchem", 1))
                    for name in self.variant_items:
                        self.assertEqual(StartedWith(name).resolve(current)(state), name == species)
                if choice == "none":
                    self.assertFalse(StartedWith("none").resolve(world)(alternative))
                    continue
                for current, state in ((world, alternative), (original, normal), (world, tracker)):
                    variant = current.get_location(f"{species} (Variant #1)")
                    self.assertFalse(variant.can_reach(state))
                    give(state, self.variant_items[species])
                    self.assertTrue(variant.can_reach(state))
                    give(state, "Joy Candy")
                    for award in ("Visit", "Resident", "Sent to Party"):
                        self.assertFalse(current.get_location(f"{species} ({award})").can_reach(state))

    def test_bunnycomb_requirements(self):
        world, state = make_world(starter="bunnycomb")
        romance = world.get_location("Bunnycomb (Romance)")
        master = world.get_location("Bunnycomb (Master Romancer)")
        for natural in (True, False):
            for radish in (True, False):
                for home in (True, False):
                    with self.subTest(natural=natural, radish=radish, home=home):
                        current = state.copy()
                        if natural:
                            give(current, "Carrot Seeds")
                        else:
                            give_xp(current, 120)
                            current.sweep_for_advancements(locations=[world.get_location("Unlock Gretchen")])
                        if radish:
                            give(current, "Radish Seeds")
                        if home:
                            give(current, "Bunnycomb Home Blueprints")
                        self.assertEqual(romance.can_reach(current), radish and home)
                        self.assertEqual(master.can_reach(current), radish and home)
                        self.assertEqual(world.get_location("Bunnycomb (Resident)").can_reach(current), natural)

    def test_opportunistic_sweep_is_isolated(self):
        slot = make_world(starter="bunnycomb")[0].fill_slot_data()
        world, normal = make_world(slot_data=slot)
        for item in ("Gooseberry Seeds", "Radish Seeds", "Bunnycomb Home Blueprints"):
            give(normal, item)
        normal.sweep_for_advancements()
        before = collected_xp(normal, 1)
        self.assertLess(before, xp_for_level(10))
        alternative = normal.copy()
        alternative.collect(world.create_item(world.glitches_item_name), prevent_sweep=True)
        alternative.sweep_for_advancements()
        self.assertGreater(collected_xp(alternative, 1), before)
        for name in ("Bunnycomb (Variant #1)", "Bunnycomb (Romance)", "Bunnycomb (Master Romancer)",
                     "Pretztail (Visit)", "Pretztail (Resident)"):
            self.assertTrue(world.get_location(name).can_reach(alternative))
            self.assertFalse(world.get_location(name).can_reach(normal))
            self.assertIn(world.get_location("XP - " + name), alternative.advancements)
            self.assertNotIn(world.get_location("XP - " + name), normal.advancements)
        self.assertIn(world.get_location("Earn Bunnycomb (Master Romancer)"), alternative.advancements)
        self.assertIn(world.get_location("Earn Pretztail (Resident)"), alternative.advancements)
        for event in ("Earn Bunnycomb (Resident)", "XP - Bunnycomb (Visit)", "XP - Bunnycomb (Resident)"):
            self.assertNotIn(world.get_location(event), alternative.advancements)
        normal.sweep_for_advancements()
        self.assertEqual(collected_xp(normal, 1), before)
        self.assertFalse(normal.has(world.glitches_item_name, 1))

    def test_normal_generation_cannot_use_opportunistic_logic(self):
        world, state = make_world(starter="bunnycomb")
        name = world.glitches_item_name
        self.assertNotIn(name, world.item_name_to_id)
        self.assertNotIn(name, {item.name for item in world.multiworld.get_items()})
        with self.assertRaises(KeyError):
            world.create_item(name)
        give(state, name)
        give(state, "Gooseberry Seeds")
        self.assertFalse(world.get_location("Bunnycomb (Variant #1)").can_reach(state))
        self.assertFalse(world.get_location("Pretztail (Visit)").can_reach(state))


class PesterIntegration(unittest.TestCase):
    def test_patch_configuration_round_trip_and_launcher(self):
        import ast
        import dataclasses
        import re
        import subprocess
        import zipfile
        import zlib
        from urllib.parse import urlsplit
        from worlds.vp_tip.patch import TiPPatch, normalize_configuration
        # Execute the actual launcher definitions without opening a Kivy window.
        # Only UI construction is excluded; parsing, validation and launch env are real.
        source = ast.parse((ROOT / "world/vp_tip/launcher.py").read_text(encoding="utf-8-sig"))
        definitions = [node for node in source.body if isinstance(node, (ast.ClassDef, ast.FunctionDef))]
        from pathlib import PureWindowsPath
        captured = []
        scheduled = []
        namespace = dict(dataclass=dataclasses.dataclass, field=dataclasses.field, Path=Path,
                         Clock=types.SimpleNamespace(schedule_interval=lambda callback, _: scheduled.append(callback)),
                         PureWindowsPath=PureWindowsPath, re=re, json=json, zipfile=zipfile, zlib=zlib,
                         urlsplit=urlsplit, TiPPatch=TiPPatch, normalize_configuration=normalize_configuration,
                         ThemedApp=object, os=__import__("os"),
                         subprocess=types.SimpleNamespace(Popen=lambda *a, **kw: captured.append(kw) or
                                                          types.SimpleNamespace(poll=lambda: None)),
                         messagebox=lambda *a, **kw: self.fail(str(a)))
        exec(compile(ast.Module(body=definitions, type_ignores=[]), "launcher.py", "exec"), namespace)
        directory = ROOT / "dist" / "patch-fixtures"
        directory.mkdir(parents=True, exist_ok=True)
        for option in (0, 1, 2):
            path = directory / f"option-{option}.aptip"
            config = {"professor_pester": option, "future_option": "retained"}
            if option == 1:
                config["starting_pinata"] = {"species": "none", "tag": None}
            elif option == 2:
                config["starting_pinata"] = {"species": "fudgehog", "tag": 58}
            TiPPatch(str(path), player=1, player_name="Offline Player", seed="OfflineSeed",
                     configuration=config).write()
            parsed = namespace["read_patch"](path)
            self.assertEqual(parsed.player, 1)
            self.assertEqual(parsed.configuration, config)
            with zipfile.ZipFile(path) as archive:
                self.assertEqual(json.loads(archive.read("session.json"))["version"], 2)
            app = namespace["TiPLauncher"]()
            app.refresh = lambda: None
            app.patch = parsed
            app.start = types.SimpleNamespace(disabled=False)
            app.game_path = types.SimpleNamespace(text=str(directory / "retip.exe"))
            app.data_root = directory.resolve()
            app.server = types.SimpleNamespace(text="offline.example")
            app.port = types.SimpleNamespace(text="38281")
            app.password = types.SimpleNamespace(text="")
            app.stop = lambda: None
            app.start_game()
            env = captured[-1]["env"]
            self.assertEqual(json.loads(env["AP_WORLD_CONFIG"]), parsed.configuration)
            self.assertEqual(env["AP_PLAYER"], "1")
        for version in (1, 2):
            path = directory / f"legacy-{version}.aptip"
            path.write_text(json.dumps({"version": version, "seed": "Old", "slot": "Player"}))
            self.assertEqual(namespace["read_patch"](path).configuration["professor_pester"], 2)
            self.assertNotIn("starting_pinata", namespace["read_patch"](path).configuration)
        from uuid import uuid4
        for enabled in (True, False):
            with self.subTest(tutorial=enabled):
                root = (directory / uuid4().hex).resolve()
                root.mkdir()
                world = make_world(tutorial=enabled)[0]
                world.generate_output(str(root))
                parsed = namespace["read_patch"](next(root.glob("*.aptip")))
                self.assertIs(parsed.configuration["tutorial"], enabled)
                self.assertEqual(parsed.configuration, world._configuration())
                app.data_root = root
                app.patch = parsed
                app.launching = False
                app.details = types.SimpleNamespace()
                bridge = root / "mods/VivaAP/plugins/VivaAP.Bridge.dll"
                bridge.parent.mkdir(parents=True)
                bridge.write_bytes("VivaApTutorialV3".encode("utf-16le"))
                mod = bridge.parent.parent
                (mod / "mod.toml").touch()
                (mod / "managed").mkdir()
                (mod / "managed/VivaAP.Client.dll").write_bytes(b"VivaApTutorialV3")
                app.game_path.text = str(root / "retip.exe")
                app.start_game()
                env = captured[-1]["env"]
                self.assertEqual(env["AP_SESSION_VERSION"], "3")
                self.assertEqual(json.loads(env["AP_WORLD_CONFIG"]), parsed.configuration)
                session = Path(env["REX_USER_DATA_ROOT"])
                verify = scheduled.pop()
                self.assertTrue(verify(0.25))
                (session / (".vivaap-ready-" + env["AP_LAUNCH_ID"])).touch()
                self.assertFalse(verify(0.25))
                bind = namespace["bind_tutorial"]
                bind(session, parsed)
                for wrong in ({}, make_world(tutorial=not enabled)[0]._configuration()):
                    with self.assertRaises(ValueError):
                        bind(session, dataclasses.replace(parsed, configuration=wrong))
                with self.assertRaises(ValueError):
                    bind(root, parsed)
        for bad in (None, 3, {}, {"species": "none"}, {"species": "none", "tag": 0},
                    {"species": "random", "tag": 3}, {"species": "raisant", "tag": 3.0},
                    {"species": "raisant", "tag": 58}):
            with self.assertRaises(ValueError):
                normalize_configuration({"starting_pinata": bad})
        for invalid in (None, [], {"professor_pester": True}, {"professor_pester": 3}):
            path = directory / "invalid.aptip"
            path.write_text(json.dumps({"version": 2, "seed": "Bad", "slot": "Player", "configuration": invalid}))
            with self.assertRaises(ValueError):
                namespace["read_patch"](path)

    def test_options_pool_and_slot_data(self):
        self.assertEqual(ProfessorPester.default, ProfessorPester.option_disable)
        self.assertEqual(all_items["Scare Away Prof. Pester"].code, 600)
        self.assertEqual(all_items["Scare Away Prof. Pester"].classification, ItemClassification.useful)
        codes = [item.code for item in all_items.values() if item.code is not None]
        self.assertEqual(len(codes), len(set(codes)))
        for value, name in enumerate(("vanilla", "shuffle", "disable")):
            with self.subTest(option=name):
                self.assertEqual(ProfessorPester.from_any(name).value, value)
                world, _ = make_world(pester=name)
                pool = world.multiworld.itempool
                self.assertEqual(len(pool), len(world.multiworld.get_unfilled_locations(1)))
                self.assertEqual(sum(item.name == "Scare Away Prof. Pester" for item in pool), int(name == "shuffle"))
                self.assertEqual(world.fill_slot_data()["professor_pester"], value)

    def test_existing_item_ids(self):
        # Frozen pre-feature catalog: adding an item must not shift any existing ID.
        entries = sorted((name, item.code) for name, item in all_items.items()
                         if name != "Scare Away Prof. Pester")
        digest = hashlib.sha256(json.dumps(entries, separators=(",", ":")).encode()).hexdigest()
        self.assertEqual(digest, "8b5d776e1a714061b00943464401385b1f3c7bcc06810641b44c0ee5d857e97d")

    def test_option_template(self):
        from Options import generate_yaml_templates
        from Utils import get_file_safe_name, local_path
        from worlds.AutoWorld import AutoWorldRegister
        worlds.AutoWorldRegister = AutoWorldRegister
        local_path.cached_path = str(ap)  # AP's data/options.yaml lives beside the installed core.
        directory = ROOT / "dist" / "templates"
        generate_yaml_templates(directory)
        template = Path(directory, get_file_safe_name(TIPWorld.game) + ".yaml").read_text(encoding="utf-8-sig")
        self.assertIn("professor_pester:", template)
        self.assertIn("tutorial:", template)
        self.assertIn("starting_pinata:", template)
        self.assertNotIn("    random:", template.split("starting_pinata:")[1].split("\n  #")[0])
        for name in ("random-vanilla", "none", *StarterIntegration.tags):
            self.assertIn(f"{name}: {50 if name == 'random-vanilla' else 0}", template.split("starting_pinata:")[1])
        for name in ("vanilla:", "shuffle:", "disable:"):
            self.assertIn(name, template)

    def test_multiworld_fill(self):
        cross_player = False
        for seed in (1, 7, 42):
            mw = MultiWorld(2)
            mw.set_seed(seed)
            mw.player_name = {1: "Pester One", 2: "Pester Two"}
            for player in (1, 2):
                mw.game[player] = TIPWorld.game
                world = TIPWorld(mw, player)
                mw.worlds[player] = world
                world.options = TIPOptions(**{name: option.from_any(option.default)
                                             for name, option in TIPOptions.type_hints.items()})
                world.options.goals = Goals({"reach_gardener_level": 20})
                world.options.professor_pester = ProfessorPester.from_any("shuffle")
                world.options.tutorial = TIPOptions.type_hints["tutorial"].from_any(player == 1)
            mw.state = CollectionState(mw)
            for stage in ("generate_early", "create_regions", "set_rules", "create_items"):
                for world in mw.worlds.values():
                    getattr(world, stage)()
            mw.state = CollectionState(mw)
            distribute_items_restrictive(mw)
            self.assertFalse(mw.get_unfilled_locations())
            for name in TutorialIntegration.required:
                recipients = [loc.item.player for loc in mw.get_filled_locations() if loc.item.name == name]
                self.assertEqual(recipients, [2])
            locations = [location for location in mw.get_filled_locations()
                         if location.item.name == "Scare Away Prof. Pester"]
            self.assertEqual(len(locations), 2)
            cross_player |= any(location.player != location.item.player for location in locations)
            state = CollectionState(mw)
            for item in mw.get_items():
                if item.name != "Scare Away Prof. Pester" and item.advancement:
                    state.collect(item, prevent_sweep=True)
            state.sweep_for_advancements()
            self.assertTrue(mw.has_beaten_game(state))
        self.assertTrue(cross_player, "Useful item never participated in cross-player placement")


if __name__ == "__main__":
    unittest.main(argv=[sys.argv[0], *test_args])
