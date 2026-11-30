"""One hidden, locked XP event per modeled positive native award identity."""

from rule_builder.rules import CanReachLocation, Has

from ... import data
from ...items import TIPItem
from ...locations import TIPLocation, award_location_names, plant_award_locations, plant_seed_names
from .event_fertilizer import compatible_fertilizer


def xp_coverage():
    """Audit every native award, including exclusions; also drives event creation."""
    for award_id, award in data.awards.items():
        xp = int(award["xp_value"])
        location = award_location_names.get(award_id, "")
        if xp == 0:
            status = "zero XP"
        elif "trick" in award["activity"]:
            status = "excluded: tricks"
        elif location:
            status = "modeled"
        elif data.species_map.get(award["subject"], {}).get("display_name") in data.legendary_pinata_names:
            status = "excluded: legendary"
        else:
            status = "excluded: no verified rule"
        yield {
            "native_event_award_id": award_id, "activity": award["activity"],
            "subject": award["subject"], "xp": xp, "status": status,
            "award_location": location,
            "xp_event": f"XP - {location}" if status == "modeled" else "",
        }


MODELED_XP_TOTAL = sum(row["xp"] for row in xp_coverage() if row["status"] == "modeled")


def plant_award_rule(award):
    if award["subject"] == "bulrush":
        rule = Has("Bullrush Flower")
    else:
        rule = Has(plant_seed_names[award["subject"]])
    if award["subject"] in {"watercress", "waterlily"}:
        rule &= Has("Ponds")
    if "_catalyse" in award["activity"]:
        # Retail Bag admission requires Orange ownership. Cocoadile tears can be
        # directed without the Bag, so that alternative does not require Orange.
        rule &= compatible_fertilizer(award["subject"])
    return rule


def create_xp_events(world):
    garden = world.get_region("Garden")
    # Represent plants separately from their XP, just like randomized animal awards.
    for location_name, award_id in plant_award_locations.items():
        garden.add_event(
            location_name=location_name, item_name=f"Award - {award_id}",
            rule=plant_award_rule(data.awards[award_id]),
            location_type=TIPLocation, item_type=TIPItem, show_in_spoiler=False,
        )
    for row in xp_coverage():
        if row["status"] != "modeled":
            continue
        garden.add_event(
            location_name=row["xp_event"], item_name=f"{row['xp']} XP",
            rule=CanReachLocation(row["award_location"]),
            location_type=TIPLocation, item_type=TIPItem, show_in_spoiler=False,
        )
