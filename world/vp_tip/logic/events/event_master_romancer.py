from typing import TYPE_CHECKING
from rule_builder.rules import CanReachLocation
from ...items import TIPItem
from ...locations import TIPLocation

if TYPE_CHECKING:
    from ...world import TIPWorld


def create_master_romancer_events(world: "TIPWorld"):
    garden = world.get_region("Garden")

    locations = [
        location.name
        for location in world.get_locations()
        if location.name.endswith(" (Master Romancer)") and location.address is not None
    ]

    for location in sorted(locations):
        garden.add_event(
            location_name=f"Earn {location}",
            item_name="Master Romancer Award",
            rule=CanReachLocation(location),
            location_type=TIPLocation,
            item_type=TIPItem,
        )
