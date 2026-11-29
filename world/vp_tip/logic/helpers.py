from rule_builder.rules import CanReachLocation, HasAny
from ..data import sour_species
from functools import reduce
from operator import and_


def append_rule(rules, location_name, requirement):
    """Append an additional AND requirement."""
    if location_name in rules:
        rules[location_name] &= requirement
    else:
        rules[location_name] = requirement


def merge_rules(*rulesets):
    merged = {}

    for rules in rulesets:
        for location_name, requirement in rules.items():
            append_rule(merged, location_name, requirement)

    return merged


def get_home_blueprint_name(pinata: str) -> str:
    """Returns the proper blueprint name for a given Pinata"""
    if "Flutterscotch" in pinata:
        pinata = "Flutterscotch"

    return f"{pinata} Home Blueprints"


def Ownable(pinata: str):
    """Shortcut for checking if a Pinata is ownable."""
    return CanReachLocation(f"{pinata} (Resident)")


def HaveFruit():
    """Rule helper for checking if any fruit is available."""
    fruits = [
        "Oak Seeds",
        "Apple Seeds",
        "Banana Seeds",
        "Blackberry Seeds",
        "Gem Seeds",
        "Blueberry Bush Seeds",
        "Palm Seeds",
        "Fir Seeds",
        "Gooseberry Seeds",
        "Hazelnut Seeds",
        "Holly Bush Seeds",
        "Monkeynut Seeds",
        "Nightshade Berry Seeds",
        "Orange Tree Seeds",
    ]

    return HasAny(*fruits)


# TODO: There's a better way to represent this if we need granular checking in the future, but for now it's just Galagoogoo wanting to see if you have all of them
def HaveTourOfSour():
    """Returns true if you have the entire Tour of Sour by taming all Sours"""

    return reduce(
        and_,
        (Ownable(sour) for sour in sorted(sour_species)),
    )
