from typing import TYPE_CHECKING
from rule_builder.rules import Has, CanReachLocation
from ...items import TIPItem
from ...locations import TIPLocation

if TYPE_CHECKING:
    from ...world import TIPWorld


def create_tool_events(world: "TIPWorld") -> None:
    garden = world.get_region("Garden")

    garden.add_event(
        location_name="Able to Dig Water",
        item_name="Ponds",
        rule=CanReachLocation("Reach Gardener Level 7"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    garden.add_event(
        location_name="Earn Sand Packet",
        item_name="Sand",
        location_type=TIPLocation,
        item_type=TIPItem,
    )
    garden.add_event(
        location_name="Earn Snow Packet",
        item_name="Snow",
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    garden.add_event(
        location_name="Buy Long Grass Packet",
        item_name="Long Grass",
        rule=CanReachLocation("Reach Gardener Level 13"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    garden.add_event(
        location_name="Unlock Fences",
        item_name="Fences",
        location_type=TIPLocation,
        item_type=TIPItem,
    )
