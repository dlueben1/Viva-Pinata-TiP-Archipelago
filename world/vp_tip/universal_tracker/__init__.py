"""Reconstruct TiP's generation inputs from the connected slot."""

from BaseClasses import PlandoOptions

from .compatibility import check_tracker_version
from ..options import Goals, ProfessorPester, StartingPinata, Tutorial
from ..patch import normalize_configuration


def restore_slot(world, slot_data: dict) -> None:
    if getattr(world.multiworld, "generation_is_fake", False):
        check_tracker_version()

    required = {"reach_gardener_level", "professor_pester", "starting_pinata"}
    missing = required.difference(slot_data)
    if missing:
        raise ValueError(f"Cannot track this TiP slot. Missing {', '.join(sorted(missing))}.")

    config = normalize_configuration(slot_data)
    world.tutorial_enabled = config.get("tutorial")
    world.tutorial_starts = tuple(config.get("tutorial_start_items", ()))
    if world.tutorial_enabled is not None:
        world.options.tutorial = Tutorial.from_any(int(world.tutorial_enabled))
    species = config["starting_pinata"]["species"]
    # Older slots recorded only the result. A fixed choice reproduces their logic.
    choice = slot_data.get("starting_pinata_option", StartingPinata.options[species])
    if type(choice) is not int or choice not in StartingPinata.options.values():
        raise ValueError("Invalid starting_pinata_option in TiP slot data.")
    starter = StartingPinata.from_any(choice)
    if starter.current_key != species and not (
        starter.current_key == "random-vanilla" and species != "none"
    ):
        raise ValueError("TiP starting pinata option and resolved species disagree.")

    goals = Goals.from_any({"reach_gardener_level": slot_data["reach_gardener_level"]})
    goals.verify(type(world), world.player_name, PlandoOptions.none)
    world.options.goals = goals
    world.options.professor_pester = ProfessorPester.from_any(config["professor_pester"])
    world.options.starting_pinata = starter
    world.resolved_starting_pinata = species
