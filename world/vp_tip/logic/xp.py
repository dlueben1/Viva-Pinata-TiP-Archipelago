"""Finite award XP, using the retail scale-1 thresholds and a zero-XP start."""

from dataclasses import dataclass
from typing import ClassVar

from rule_builder.rules import Rule, True_

from ..data import load_csv


XP_DENOMINATIONS = (2, 4, 8, 16, 32, 64, 100)
GARDENER_LEVEL_THRESHOLDS = tuple(
    int(row["cumulative_xp"])
    for row in load_csv("gardener_level_thresholds.csv", "gardener_level").values()
)


def xp_for_level(level: int) -> int:
    """Level 1 is 0 XP; the native table covers 1..191, then adds 156/level."""
    if isinstance(level, bool) or not isinstance(level, int) or not 1 <= level <= 9999:
        raise ValueError(f"Invalid Gardener Level: {level!r}")
    if level <= len(GARDENER_LEVEL_THRESHOLDS):
        return GARDENER_LEVEL_THRESHOLDS[level - 1]
    return GARDENER_LEVEL_THRESHOLDS[-1] + 156 * (level - len(GARDENER_LEVEL_THRESHOLDS))


def collected_xp(state, player: int) -> int:
    return sum(value * state.count(f"{value} XP", player) for value in XP_DENOMINATIONS)


@dataclass
class XP(Rule, game="Viva Pinata: Trouble in Paradise"):
    """Count collected XP events only. Reachability is handled by AP event sweeping."""

    amount: int

    def __post_init__(self):
        super().__post_init__()
        if isinstance(self.amount, bool) or not isinstance(self.amount, int) or self.amount < 0:
            raise ValueError("XP must be a nonnegative integer")

    def _instantiate(self, world):
        if self.amount == 0:
            return True_().resolve(world)
        return self.Resolved(
            self.amount, player=world.player,
            caching_enabled=getattr(world, "rule_caching_enabled", False),
        )

    def __str__(self):
        return f"XP({self.amount})"

    class Resolved(Rule.Resolved):
        amount: int
        # Seven counter reads are cheap. Parent composites still need dependencies.
        skip_cache: ClassVar[bool] = True

        def _evaluate(self, state):
            return collected_xp(state, self.player) >= self.amount

        def item_dependencies(self):
            return {f"{value} XP": {id(self)} for value in XP_DENOMINATIONS}

        def __str__(self):
            return f"XP({self.amount})"


def GardenerLevel(level: int):
    return XP(xp_for_level(level))
