from pathlib import Path

from .logic.events.event_master_romancer import create_master_romancer_events
from .logic.events.event_tools import create_tool_events
from .logic.events.event_bart import create_bart_events
from .logic.events.event_gretchen import create_gretchen_events
from .logic.events.event_residents import create_resident_events
from .logic.events.events_arfur import create_arfur_events
from .logic.events.event_fertilizer import create_fertilizer_events
from .logic.events.event_flowers import create_flower_events
from .logic.events.event_xp import create_xp_events, MODELED_XP_TOTAL
from .logic.xp import GardenerLevel, xp_for_level
from .logic.rules import apply_rules
from worlds.AutoWorld import World, WebWorld
from Options import OptionGroup
from BaseClasses import ItemClassification, Region
from .options import TIPOptions, ProfessorPester, StartingPinata, Tutorial
from .patch import STARTER_TAGS, TUTORIAL_ITEMS, TiPPatch, starter_configuration
from .universal_tracker import restore_slot
from .items import (
    TIPItem,
    all_items,
    pinata_home_blueprints,
    candy_items,
    produce_items,
    garden_items,
    paperpet_items,
    item_groups,
    seed_items,
)

from .locations import (
    TIPLocation,
    all_locations,
    award_locations,
    get_rank_locations,
)


class TIPWebWorld(WebWorld):
    option_groups = [
        OptionGroup("Starting Conditions", [StartingPinata, Tutorial]),
        OptionGroup("Quality of Life", [ProfessorPester]),
    ]


class TIPWorld(World):
    game = "Viva Pinata: Trouble in Paradise"
    web = TIPWebWorld()

    options_dataclass = TIPOptions
    options: TIPOptions
    resolved_starting_pinata: str | None = None
    # None is reserved for tracker reconstruction of a pre-policy slot.
    tutorial_enabled: bool | None = None
    tutorial_starts: tuple[int, ...] = ()

    item_name_groups = item_groups
    location_name_groups = {
        "Master Romancer Awards": {
            name for name in award_locations if name.endswith(" (Master Romancer)")
        }
    }

    # All Locations and Items (whether used or not)
    location_name_to_id = all_locations
    item_name_to_id: dict[str, int] = {
        name: data.code for name, data in all_items.items() if data.code is not None
    }

    # region Universal Tracker Support

    ut_can_gen_without_yaml = True
    glitches_item_name = "Opportunistic Logic"

    @staticmethod
    def interpret_slot_data(slot_data: dict) -> dict:
        if not slot_data:
            raise ValueError("Cannot track TiP without slot data.")
        return slot_data

    # endregion

    def generate_early(self) -> None:
        passthrough = getattr(self.multiworld, "re_gen_passthrough", None)
        if passthrough and self.game in passthrough:
            restore_slot(self, passthrough[self.game])
        elif self.tutorial_enabled is None:
            self.tutorial_enabled = bool(self.options.tutorial.value)
            inventory = self.options.start_inventory.value
            self.tutorial_starts = tuple(
                code
                for code, name in TUTORIAL_ITEMS.items()
                if self.tutorial_enabled or inventory.get(name, 0) > 0
            )
            # AP processes start_inventory after generate_early. These are unique
            # entitlements, even if the YAML requested multiple copies.
            for code in self.tutorial_starts:
                name = TUTORIAL_ITEMS[code]
                if self.item_name_to_id[name] != code:
                    raise ValueError(f"Tutorial item ID changed for {name}.")
                if name in inventory:
                    inventory[name] = 1

        goal = self.options.goals.value.get("reach_gardener_level", 0)
        if goal and xp_for_level(goal) > MODELED_XP_TOTAL:
            raise ValueError(
                f"Gardener Level {goal} requires {xp_for_level(goal):,} XP, but the "
                f"modeled award catalog contains only {MODELED_XP_TOTAL:,} XP "
                "(legendary and trick XP excluded). Choose a reachable goal."
            )

        if self.resolved_starting_pinata is None:
            choice = self.options.starting_pinata.current_key
            self.resolved_starting_pinata = (
                self.random.choice(tuple(STARTER_TAGS))
                if choice == "random-vanilla"
                else choice
            )

    def create_regions(self) -> None:
        menu = Region("Menu", self.player, self.multiworld)
        garden = Region("Garden", self.player, self.multiworld)

        # Determine the player's goals for this session
        goals = self.options.goals.value

        # See if there are any Gardener Level goals set
        enabled_rank_locations = {}
        if goals["reach_gardener_level"]:
            goal_level = goals["reach_gardener_level"]
            enabled_rank_locations = get_rank_locations(goal_level)

        # Grab all award locations
        enabled_award_locations = award_locations

        garden.add_locations(enabled_rank_locations, TIPLocation)
        garden.add_locations(enabled_award_locations, TIPLocation)

        menu.connect(garden)
        self.multiworld.regions.extend([menu, garden])

        # Build all Event items
        create_bart_events(self)
        create_gretchen_events(self)
        create_resident_events(self)
        create_master_romancer_events(self)
        create_tool_events(self)
        create_flower_events(self)
        create_arfur_events(self)
        create_fertilizer_events(self)
        create_xp_events(self)

    # Note: The rules are complicated, so you'll find them in the `logic` folder
    def set_rules(self) -> None:
        """Apply the many logic rules to the randomizer"""
        apply_rules(self, self.options)
        goal = self.options.goals.value.get("reach_gardener_level", 0)
        self.multiworld.completion_condition[self.player] = GardenerLevel(
            goal or 1
        ).resolve(self)

    # region Items

    def create_item(self, name: str) -> TIPItem:
        """Creates an item instance based on its name"""
        if name == self.glitches_item_name and getattr(
            self.multiworld, "generation_is_fake", False
        ):
            return TIPItem(name, ItemClassification.progression, None, self.player)
        data = all_items[name]
        return TIPItem(name, data.classification, data.code, self.player)

    def get_filler_item_name(self) -> str:
        """Returns the name of the filler item needed if the pool needs more items"""
        return "10 Coins"

    def create_filler(self) -> TIPItem:
        """Creates a filler item instance"""
        return self.create_item(self.get_filler_item_name())

    def create_items(self) -> None:
        """Build the itempool based on user settings."""

        locations = self.multiworld.get_unfilled_locations(self.player)

        # Use the actual precollection list, including AP's user-specified starts.
        starting = {TUTORIAL_ITEMS[code] for code in self.tutorial_starts}
        existing = {
            item.name for item in self.multiworld.precollected_items[self.player]
        }
        for code in self.tutorial_starts:
            name = TUTORIAL_ITEMS[code]
            if name not in existing:
                self.multiworld.push_precollected(self.create_item(name))

        items = [
            self.create_item(name)
            for name in pinata_home_blueprints
            if name not in starting
        ]
        items.extend([self.create_item(name) for name in candy_items])
        items.extend([self.create_item(name) for name in garden_items])
        items.extend([self.create_item(name) for name in produce_items])
        items.extend([self.create_item(name) for name in paperpet_items])
        items.extend(
            self.create_item(name) for name in seed_items if name not in starting
        )
        if self.options.professor_pester == ProfessorPester.option_shuffle:
            items.append(self.create_item("Scare Away Prof. Pester"))

        # Ensure there are enough locations
        if len(items) > len(locations):
            raise ValueError(
                f"Not enough locations for the item pool: "
                f"{len(items)} items, {len(locations)} locations."
            )

        # Fill 10% of remaining locations with useful coin rewards
        remaining = len(locations) - len(items)
        items.extend(self.create_item("500 Coins") for _ in range(remaining // 10))

        # Fill remaining locations with ordinary filler
        while len(items) < len(locations):
            items.append(self.create_filler())

        # Give Archipelago the completed itempool
        self.multiworld.itempool.extend(items)

    # endregion

    def _configuration(self) -> dict:
        if self.resolved_starting_pinata is None:
            raise RuntimeError("Starting piñata has not been resolved.")
        config = {
            "professor_pester": self.options.professor_pester.value,
            "starting_pinata": starter_configuration(self.resolved_starting_pinata),
        }
        if self.tutorial_enabled is not None:
            config.update(
                tutorial=self.tutorial_enabled,
                tutorial_start_items=list(self.tutorial_starts),
            )
        return config

    def fill_slot_data(self) -> dict:
        return {
            "starting_pinata_option": self.options.starting_pinata.value,
            "reach_gardener_level": self.options.goals.value.get(
                "reach_gardener_level", 0
            ),
            **self._configuration(),
        }

    def generate_output(self, output_directory: str) -> None:
        """Generate the player-specific VivaAP launcher patch (.aptip) file."""
        # Hosts without TiP use the standard filename to associate the slot.
        filename = (
            self.multiworld.get_out_file_name_base(self.player)
            + TiPPatch.patch_file_ending
        )
        output_path = Path(output_directory) / filename
        TiPPatch(
            str(output_path),
            player=self.player,
            player_name=self.multiworld.get_player_name(self.player),
            seed=self.multiworld.seed_name,
            configuration=self._configuration(),
        ).write()
