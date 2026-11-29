from typing import TYPE_CHECKING
from ..xp import GardenerLevel
from ...items import TIPItem
from ...locations import TIPLocation

if TYPE_CHECKING:
    from ...world import TIPWorld


def create_arfur_events(world: "TIPWorld") -> None:
    garden = world.get_region("Garden")

    garden.add_event(
        location_name="Unlock Weedlings",
        item_name="Weedlings",
        rule=GardenerLevel(10),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    garden.add_event(
        location_name="Unlock Watchlings",
        item_name="Watchlings",
        rule=GardenerLevel(16),
        location_type=TIPLocation,
        item_type=TIPItem,
    )
