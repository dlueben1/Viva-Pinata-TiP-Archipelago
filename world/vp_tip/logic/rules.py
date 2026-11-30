from typing import TYPE_CHECKING
from ..options import TIPOptions
from .helpers import merge_rules
from ..constants import MIN_GARDENER_LEVEL
from .. import data
from ..locations import plant_award_locations
from .events.event_xp import plant_award_rule
from .requirements.pinata_requirements import get_pinata_requirement_rules
from .xp import GardenerLevel

if TYPE_CHECKING:
    from ..world import TIPWorld


def apply_rules(world: "TIPWorld", options: TIPOptions) -> None:
    """Entry point for applying all logic rules to the randomizer."""

    rules = merge_rules(
        get_gardener_level_rules(options),
        get_pinata_requirement_rules(world, options),
        {
            name: plant_award_rule(data.awards[award_id])
            for name, award_id in plant_award_locations.items()
        },
    )

    # Register all completed rules with Archipelago
    for location_name, rule in rules.items():
        world.set_rule(
            world.get_location(location_name),
            rule,
        )


# region Gardener Level Rules


def get_gardener_level_rules(options: TIPOptions):
    # Determine the highest Gardener Level within the goal set by the options
    goal_level = options.goals.value["reach_gardener_level"]

    # Level checks are observations of XP, never prerequisites for capabilities.
    return {
        f"Reach Gardener Level {level}": GardenerLevel(level)
        for level in range(
            MIN_GARDENER_LEVEL,
            goal_level + 1,
        )
    }


# endregion
