from typing import TYPE_CHECKING
from ..helpers import Ownable
from ...items import TIPItem
from ...locations import TIPLocation

if TYPE_CHECKING:
    from ...world import TIPWorld


def create_resident_events(world: "TIPWorld") -> None:
    """Each Pinata that becomes a resident creates a 'Resident Species' event"""
    garden = world.get_region("Garden")

    arctic_pinatas = [
        "Flapyak",
        "Lemmoning",
        "Pengum",
        "Jeli",
        "Robean",
        "Polollybear",
        "Moojoo",
    ]

    resident_locations = [
        location.name
        for location in world.get_locations()
        if location.name.endswith(" (Resident)") and location.address is not None
    ]

    for location in sorted(resident_locations):
        garden.add_event(
            location_name=f"Earn {location}",
            item_name="Species",
            rule=Ownable(location.removesuffix(" (Resident)")),
            location_type=TIPLocation,
            item_type=TIPItem,
        )

        if "Flutterscotch" in location:
            color = location.replace(" Flutterscotch (Resident)", "")
            garden.add_event(
                location_name=f"Earn Unique {location}",
                item_name="Unique Flutterscotch",
                rule=Ownable(f"{color} Flutterscotch"),
                location_type=TIPLocation,
                item_type=TIPItem,
            )

        if any(pinata in location for pinata in arctic_pinatas):
            garden.add_event(
                location_name=f"Earn Arctic {location}",
                item_name="Arctic Pinata",
                rule=Ownable(location.removesuffix(" (Resident)")),
                location_type=TIPLocation,
                item_type=TIPItem,
            )
