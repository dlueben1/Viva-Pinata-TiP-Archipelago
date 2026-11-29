"""Replace these vanilla access events with randomized items when appropriate."""

from rule_builder.rules import Has, Or

from ... import data
from ...items import TIPItem
from ...locations import TIPLocation
from ..helpers import Ownable
from ..xp import GardenerLevel


FERTILIZERS = {
    internal_name: (
        f"{row['display_name']} Fertilizer" if internal_name != "Fertiliser_beggarsmix"
        else row["display_name"], int(row["unlock_level"]),
    )
    # Display-name indexing loses Fertiliser_orange to the fruit named Orange.
    for internal_name, row in data.load_csv("lottie_catalog.csv", "internal_name").items()
    if row["shop_section"] == "Fertilizer"
}
PLANT_FERTILIZERS = data.load_csv("plant_fertilizers.csv", "subject")


def create_fertilizer_events(world):
    garden = world.get_region("Garden")
    for item_name, level in FERTILIZERS.values():
        garden.add_event(
            location_name=f"Unlock {item_name}", item_name=item_name,
            rule=GardenerLevel(level), location_type=TIPLocation, item_type=TIPItem,
            show_in_spoiler=False,
        )
    garden.add_event(
        location_name="Obtain Cocoadile Tears", item_name="Cocoadile Tears",
        rule=Ownable("Cocoadile"), location_type=TIPLocation, item_type=TIPItem,
        show_in_spoiler=False,
    )


def compatible_fertilizer(subject):
    row = PLANT_FERTILIZERS[subject]
    names = row["compatible_fertilizers"].split(";")
    shop = Or(*(Has(name) for name in names if name != "Cocoadile Tears"))
    rule = Has("Orange Fertilizer") & shop
    if "Cocoadile Tears" in names:
        rule |= Has("Cocoadile Tears")
    return rule
