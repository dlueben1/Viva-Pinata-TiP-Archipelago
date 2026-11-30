from BaseClasses import Location, LocationProgressType
from .constants import MIN_GARDENER_LEVEL, MAX_GARDENER_LEVEL, AWARD_CHECK_BASE_OFFSET
from . import data
from .items import seed_item_names


# Instance Data for TiP Locations
class TIPLocation(Location):
    game = "Viva Pinata: Trouble in Paradise"


# region All Location Definitions

# Enumerate the Gardener Level/Rank Locations
rank_locations = {
    f"Reach Gardener Level {level}": level
    for level in range(MIN_GARDENER_LEVEL, MAX_GARDENER_LEVEL + 1)
}

# Load all the Award Locations
award_locations = {}
# Authoritative native identity -> logical location, shared with XP generation.
award_location_names = {}
id = AWARD_CHECK_BASE_OFFSET - 1
for award in data.awards.values():
    # Enumerate the ID every check, and leave skipped checks "blank" for easy consistency with the client during development
    id += 1

    # TEMP: The "award for trapping a pinata" is ignored for now
    if (
        award["activity"] == "animal_resident_arctic"
        or award["activity"] == "animal_resident_desert"
    ):
        continue

    # Plant awards are added below using their seed names.
    if not award["activity"].startswith("animal_"):
        continue

    # Handle Sours
    subject = award["subject"]
    is_sour = subject.endswith("pest")
    if is_sour:
        subject = subject.removesuffix("pest")

    # TEMP: Legendary Pinata awards are ignored for now
    if data.species_map[subject]["display_name"] in data.legendary_pinata_names:
        continue

    # Determine the Activity we're getting an award for
    activity_name = None
    for activity in data.activity_map:
        if activity in award["activity"]:
            activity_name = data.activity_map[activity]["display_name"]
            break

    # If the activity is invalid/unknown, then skip this award
    if activity_name is None:
        continue

    # Find the target for the Award
    target = None
    for pinata in data.species_map:
        if subject == pinata:
            target = data.species_map[pinata]["display_name"]
            break

    # TEMP: Ignore subjects we can't find in the species map
    if target is None:
        continue

    if is_sour:
        target = f"Sour {target}"

    # Build the check
    location_name = f"{target} ({activity_name})"
    if location_name in award_locations:
        raise ValueError(f"Duplicate native award location: {location_name}")
    award_locations[location_name] = id
    award_location_names[award["native_event_award_id"]] = location_name

# Plant awards share the native catalog enumeration with animal awards.
plant_seed_names = {}
for display_name, seed in data.catalog_costolot.items():
    if seed["ap_control"] == "1" and seed["shop_section"] == "Seed":
        subject = seed["internal_name"].removeprefix("Seed_")
        if subject == "birdofparadiseplant":
            subject = "birdofparadise"
        plant_seed_names[subject] = seed_item_names[seed["internal_name"]]

plant_award_locations = {}
for catalog_index, (award_id, award) in enumerate(data.awards.items()):
    if not award["activity"].startswith(("plant_", "biftree_")):
        continue
    activity_name = next(
        (row["display_name"] for activity, row in data.activity_map.items()
         if award["activity"].startswith(f"{activity}_")), None,
    )
    if activity_name is None:
        continue
    plant_name = plant_seed_names[award["subject"]].removesuffix(" Seeds")
    location_name = f"{plant_name} ({activity_name})"
    if location_name in award_locations:
        raise ValueError(f"Duplicate plant award location: {location_name}")
    award_locations[location_name] = catalog_index + AWARD_CHECK_BASE_OFFSET
    plant_award_locations[location_name] = award_id
    award_location_names[award_id] = location_name

# Collection of all Locations
all_locations = {**rank_locations, **award_locations}

# endregion

# region Location Helpers


def get_rank_locations(goal_level: int) -> dict[str, int]:
    """Return only Gardener Level checks up to the goal."""

    # If the gardener level is invalid, don't return any locations
    if goal_level < MIN_GARDENER_LEVEL or goal_level > MAX_GARDENER_LEVEL:
        return {}

    return {
        f"Reach Gardener Level {level}": rank_locations[f"Reach Gardener Level {level}"]
        for level in range(MIN_GARDENER_LEVEL, goal_level + 1)
    }


# endregion
