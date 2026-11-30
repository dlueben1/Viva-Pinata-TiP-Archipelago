from typing import TYPE_CHECKING
from rule_builder.rules import Has
from ...items import TIPItem
from ...locations import TIPLocation

if TYPE_CHECKING:
    from ...world import TIPWorld


def create_flower_events(world: "TIPWorld") -> None:
    garden = world.get_region("Garden")

    garden.add_event(
        location_name="Grow Water Lily Flower",
        item_name="Water Lily Flower",
        rule=Has("Water Lily Seeds") & Has("Ponds"),
        location_type=TIPLocation,
        item_type=TIPItem,
        show_in_spoiler=False,
    )

    garden.add_event(
        location_name="Grow Watercress Flower",
        item_name="Watercress Flower",
        rule=Has("Watercress Seeds") & Has("Ponds"),
        location_type=TIPLocation,
        item_type=TIPItem,
        show_in_spoiler=False,
    )

    garden.add_event(
        location_name="Grow Bullrush Flower",
        item_name="Bullrush Flower",
        rule=Has("Bullrush Seeds") & Has("Ponds"),
        location_type=TIPLocation,
        item_type=TIPItem,
        show_in_spoiler=False,
    )
