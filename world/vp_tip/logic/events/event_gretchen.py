from typing import TYPE_CHECKING

from ..xp import GardenerLevel
from ...items import TIPItem
from ...locations import TIPLocation

if TYPE_CHECKING:
    from ...world import TIPWorld


def create_gretchen_events(world: "TIPWorld") -> None:
    world.get_region("Garden").add_event(
        location_name="Unlock Gretchen",
        item_name="Gretchen Fetchem",
        rule=GardenerLevel(10),
        location_type=TIPLocation,
        item_type=TIPItem,
    )
