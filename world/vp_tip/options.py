from dataclasses import dataclass
from .constants import MIN_GARDENER_LEVEL, MAX_GARDENER_LEVEL
from Options import (
    OptionDict,
    ProgressionBalancing,
    ExcludeLocations,
    OptionError,
    Choice,
    Range,
    Option,
    OptionGroup,
    Toggle,
    DeathLink,
    DefaultOnToggle,
    PerGameCommonOptions,
)
from BaseClasses import PlandoOptions
from worlds.AutoWorld import World
import numbers

# region Goal Options


# Eventually, when there's more than one goal, might be better to make this a GoalDict
# Shoutout to the DK64 Archipelago which gave me a good template to work with on this kind of option
class Goals(OptionDict):
    """Determines your clear condition(s) for this Multiworld session.

    Valid Keys/Options:
    - reach_gardener_level: If non-zero, reaching the specified gardener level is required to clear the session. Valid values are 2 - 196, inclusive.
      The current XP model excludes legendary awards, so levels 195 and 196 are rejected during generation.
    """

    display_name = "Goals"

    # The minimum value for any goal option (not including 0, which is always an option, and represents an "unused" goal)
    min_values_dict: dict[str, int] = {"reach_gardener_level": MIN_GARDENER_LEVEL}

    # The maximum value for each goal option
    max_values_dict: dict[str, int] = {"reach_gardener_level": MAX_GARDENER_LEVEL}

    # The default/recommended goal(s)
    default = {"reach_gardener_level": 30}

    # Validator for Goals
    def verify(
        self, world: type[World], player_name: str, plando_options: PlandoOptions
    ) -> None:
        super(Goals, self).verify(world, player_name, plando_options)

        # Instead of failing on one error and hiding others, which takes multiple generations, collect all
        all_errors = []

        # Validate each goal
        for key, value in self.value.items():
            # Minimum allowed value for this goal
            min = self.min_values_dict[key]

            # Maximum allowed value for this goal
            max = self.max_values_dict[key]

            # Check if it's a valid number
            if isinstance(value, numbers.Integral):
                value = int(value)
                if value > max:
                    all_errors.append(
                        f"{key}: {value} is higher than the goal's maximum allowed value ({max})"
                    )
                elif value < min and value != 0:
                    all_errors.append(
                        f"{key}: {value} is lower than the goal's minimum allowed value ({min}). Use 0 if the goal should not be used."
                    )
            # It's not a valid number
            else:
                all_errors.append(
                    f"{key}: {value} is not a valid value. Please use a number between {min} and {max}, or 0 if this goal should not be used."
                )

        # Return all errors
        if all_errors:
            raise OptionError(
                "Found error(s) with option 'Goals':\n" + "\n".join(all_errors)
            )


class TIPExcludeLocations(ExcludeLocations):
    """Recommended: Disable Master Romancer Awards for people who aren't familiar with VP/AP"""

    default = ["Master Romancer Awards"]


class TIPProgressionBalancing(ProgressionBalancing):
    """Recommended: Using a larger value for progression balancing makes progression easier during the Alpha Development of Viva Pinata TiP AP.

    The default during Alpha Development is 70."""

    # Until logic is kinder/fully balanced, use a conservative default value for progression balancing.
    default = 70


# endregion

# region Starting Conditions


class Tutorial(Toggle):
    """Toggles whether Langston's three introductory challenges are disabled or required.

    Unlike the Vanilla game, this can't be a game-time decision, because it would affect
    how logic/item distribution is handled.

    If you select "false", the tutorial challenges are disabled, and there are no Poppies
    in your starting gardens. Poppy Seeds will be shuffled into the Multiworld, and you
    won't receive the three post office packages for the tutorial items (Sweetle, Bispotti,
    and Bispotti Home).

    If you select "true", you start with Bispotti Home Blueprints, Poppy Seeds and Daisy Seeds
    unlocked from the start. But, you **must** complete the tutorial missions as they cannot be
    skipped.
    """

    display_name = "Tutorial"
    default = 0


class StartingPinata(Choice):
    """Choose the starting resident for every new normal garden in this playthrough.

    Random-vanilla picks one of the six species with equal odds during generation.
    None leaves the pen empty. Once Gretchen opens at level 10, logic counts
    the starting species as available without granting its Resident award.
    """

    display_name = "Starting Piñata"
    # AP derives YAML keys from option_ attributes. A hyphen needs a literal key.
    locals()["option_random-vanilla"] = 0
    option_none = 1
    option_raisant = 2
    option_pretztail = 3
    option_lickatoad = 4
    option_syrupent = 5
    option_fudgehog = 6
    option_bunnycomb = 7
    default = 0

    @classmethod
    def from_any(cls, data):
        # Choice stringifies Python None, which would silently empty the pen.
        if data is None:
            raise KeyError(
                "Use starting_pinata: none for an empty pen, or random-vanilla for a species."
            )
        return super().from_any(data)


# endregion

# region Quality of Life


class ProfessorPester(Choice):
    """Controls Professor Pester's appearances in your garden.

    Vanilla: Professor Pester appears and behaves normally.
    Shuffle: An item is added to the item pool that permanently scares Professor Pester away when received.
    Disable: Professor Pester never appears.
    """

    display_name = "Professor Pester"
    option_vanilla = 0
    option_shuffle = 1
    option_disable = 2
    default = option_disable


# endregion


@dataclass
class TIPOptions(PerGameCommonOptions):
    goals: Goals
    exclude_locations: TIPExcludeLocations
    progression_balancing: TIPProgressionBalancing
    starting_pinata: StartingPinata
    tutorial: Tutorial
    professor_pester: ProfessorPester
