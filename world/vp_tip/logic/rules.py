from typing import TYPE_CHECKING
from rule_builder.rules import Has, CanReachLocation
from ..options import TIPOptions
from .helpers import append_rule, merge_rules
from ..constants import MIN_GARDENER_LEVEL
from .requirements.pinata_requirements import get_pinata_requirement_rules

if TYPE_CHECKING:
    from ..world import TIPWorld


def apply_rules(world: "TIPWorld", options: TIPOptions) -> None:
    """Entry point for applying all logic rules to the randomizer."""

    rules = merge_rules(
        get_gardener_level_rules(options),
        get_pinata_requirement_rules(world, options),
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

    # Stitch each Gardener Level location to require the previous level
    return {
        f"Reach Gardener Level {level}": CanReachLocation(
            f"Reach Gardener Level {level - 1}"
        )
        for level in range(
            MIN_GARDENER_LEVEL + 1,
            goal_level + 1,
        )
    }


# endregion
