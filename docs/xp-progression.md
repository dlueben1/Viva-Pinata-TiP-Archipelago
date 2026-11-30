# XP and Gardener Level logic

The APWorld models **837 distinct native awards worth 10,718 XP**. XP is a logical
progression resource; this change does not alter the C# client or native gameplay.
All existing 723 animal checks and their IDs remain enabled for every goal.
Together with 114 plant checks, there are 837 randomized award locations, or
866 network locations including Gardener Levels 2 through 30 at the default goal.

## Accounting

| Native award category | Awards | XP | Treatment |
| --- | ---: | ---: | --- |
| Non-legendary animals, including Sours | 723 | 9,564 | Existing randomized award checks |
| Plant and tree growth | 47 | 578 | Randomized award checks |
| Plant and tree fertilization | 67 | 576 | Randomized award checks |
| Legendary animals | 4 | 328 | Excluded |
| Zero-XP awards | 41 | 0 | No XP event |
| Full catalog | 882 | 11,046 | 837 modeled positive awards |

[xp-coverage.csv](xp-coverage.csv) records every native identifier, XP value,
modeled award location, generated XP event, and exclusion. It is generated from
`logic.events.event_xp.xp_coverage()`; the integration suite checks that it is
current. No trick XP is modeled, and no trick records occur in this catalog.
There are no unresolved positive-XP exclusions beyond the four legendary awards:

| Identifier (after `aid_reqspinata_pinata_awards_`) | XP |
| --- | ---: |
| `animal_party_gold5_dragon` | 100 |
| `animal_party_gold5_zz3dinosaur` | 100 |
| `animal_resident_gold4_dragon` | 64 |
| `animal_resident_gold4_zz3dinosaur` | 64 |

## Architecture

`locations.award_location_names` is the shared native-ID-to-location registry.
The animal and plant location generators populate it without changing existing IDs. Plant
names use the actual generated seed item mapping, including the sole native
subject alias `birdofparadise -> Seed_birdofparadiseplant`.

Each modeled award has one hidden `XP - <award location>` event whose Rule Builder
rule is `CanReachLocation(<award location>)`. Its locked progression item is one
of `2 XP`, `4 XP`, `8 XP`, `16 XP`, `32 XP`, `64 XP`, or `100 XP`. Internal locations
and items have no network IDs and consume no randomized slots. Animal XP inherits
the complete existing award rule, including accessories and universal rules.

All 114 native plant awards are network locations in Garden, replacing their
former hidden award events at the same logical names. Their IDs use the full
native catalog's zero-based row index plus 200, filling the reserved gaps without
renumbering animal awards or items. The separate hidden XP events remain the sole
XP sources. Growth requires its seed; Water Lily and Watercress also require Ponds,
and Bullrush uses the seed-and-Ponds Bullrush Flower capability. The existing
Water Lily Flower and Watercress Flower capabilities are preserved. Bonus growth
uses `plant_award_rule()` and `compatible_fertilizer()`; ordinary growth requires
no fertilizer. Only actual native awards are included: no extra bonus stages are
created for plants without them.

The installed Rule Builder has no weighted-item-count rule. `XP(amount)` is a
registered custom rule that sums collected XP item counts and never traverses
locations. Its resolved rule supplies all seven item dependencies and skips its
own cache because seven counter reads are cheap. Parent rules can still cache and
invalidate normally. Serialization, composition, collect/remove invalidation,
and the installed core's progression sweeping are covered by integration checks.
AP's ordinary once-per-event sweeping supplies the least fixed point: an award
cannot finance its own XP prerequisite.

`GardenerLevel(level)` translates to `XP(xp_for_level(level))`. Species, Sours,
Bart, tools, helpers, fertilizers, actual level checks, and the completion
condition use this helper. Capabilities never depend on networked level check
names, so a level-2 goal still supports level-38 species logic.

## Native thresholds and fertilizer data

`data/gardener_level_thresholds.csv` bundles the exact cumulative table for levels
1..191. It was checked against all 191 native rows and the existing research CSV;
the original 192-row payload, including unused row 0, has SHA-256
`3f888c4ce0d2e61cb354e9bcaae94c1459153d45b4160917c7bbcec9ac77a8d2`.
Level 1 starts at **0 XP**; the conditional native 168-XP content fallback is not
an ordinary starting grant. At the original scale of 1, levels above 191 add
156 XP each. Level 191 requires 10,212 XP; level 194 requires 10,680 XP; level 196
requires 10,992 XP. Earlier levels use no approximation.

Generation explicitly rejects goals 195 and 196, which exceed the 10,718-XP
catalog budget. Goal values are never reduced automatically. Level 194 is
representable and passes the full-inventory logical closure check; that is not a
claim of runtime gameplay validation or a generation sample at that goal.

`data/plant_fertilizers.csv` centralizes accepted alternatives for all 39 fertilizable
subjects, covering all 67 awards. Each plant descriptor's `+0x370` resource key was
matched to its original named mask resource and its payload read from the retail
pack. The native mask consumer was rechecked in the existing retail Ghidra program.
All compatibility mappings are statically verified; none were guessed from colors.
Oak accepts Green or Brown; Snowdrop accepts Blue or Green. Every modeled subject
also accepts Special Mix and Cocoadile Tears by its native mask.

Fertilizer capability events use the catalog's native unlock levels: Orange 6,
Purple 6, Blue 7, Red 9, Yellow 9, Brown 10, Green 14, Special Mix 20. These rows are
loaded by internal identity because display-name indexing discards Orange
fertilizer in favor of the fruit also named Orange. Shop fertilizer use additionally
requires Orange access for the existing native Bag gate. Cocoadile Tears access
uses `Ownable("Cocoadile")` and bypasses the Bag. The behavioral source describes
[directing a tamed Cocoadile to fertilize plants](https://pinataisland.info/viva/Sour_Cocoadile).

There are no remaining fertilizer-compatibility or threshold-table questions for
the modeled awards. Applying fertilizers at the correct growth windows, repeatable
resource access, and ordinary tool/shop availability are gameplay abstractions;
the solver does not simulate quantities or timing. Native findings are static:
this implementation did not run the game or validate these assumptions in-game.
Original XP research, exact descriptor bindings, offsets, and confidence records
remain in ignored `.research/xp/` and are not needed for APWorld generation.

## Validation

Build the APWorld:

```powershell
.\build_world.ps1
```

Plant-location verification used the rebuilt archive and the installed AP core
with Python 3.13. One-off checks compared every prior network ID and item ID,
all 114 serialized plant rules, and the complete XP coverage table against a
pre-change snapshot. Every modeled award's ID matches the client's catalog
lookup. Locations and XP events are unique; all rule references resolve.

All 47 ordinary growth rules work without fertilizer. All 67 bonus growth rules
remain blocked without fertilizer access; each accepted/incompatible shop
fertilizer, the Orange Bag gate, and the Tears alternative were checked against
`plant_fertilizers.csv`. Seed and aquatic terrain gates and every fertilizer
unlock's XP boundary passed. The fertilizer events, flower capabilities,
piñata rules and native/client sources are unchanged.

Six restrictive fills and fresh-state sphere replays passed: solo goal/seed
**2/1, 20/7, 30/42, 194/7**, two players at **30/30, seed 42**, and three players
at **2/20/30, seed 7**. Every randomized location was filled and reached, each
player completed their goal and reached exactly **10,718 XP**, and repeated
event sweeps added no XP. The multiworld cases delivered cross-player items.
Network counts for solo goals 2, 20, 30 and 194 are **838, 856, 866 and 1,030**.
These checks found no progression stalls or self-funding XP cycles.

Complete `Generate.main()` / `Main.main()` runs also passed for solo goal 30,
seed 42, and two goal-30 players, seed 7, including progression balancing,
accessibility checks and spoiler generation. Both output ZIPs contain server
multidata, player `.aptip` patches and a spoiler log. Each serialized slot has
866 locations, including all 114 native plant IDs. The APWorld archive passed
ZIP integrity and exact source/data packaging checks; `git diff --check` passed.

At goal 30, the automatic pool contains **866 items**: 196 existing catalog items,
67 useful `500 Coins` rewards (10% of the remaining 670 slots), and 603 ordinary
`10 Coins` fillers. No item type or option was added. Fifteen applicable existing
XP regression checks also passed, including circular XP, fertilizer alternatives,
thresholds, rule caching, impossible goals and full-inventory closure. The legacy
runner's animal-only count/ID snapshots predate plant randomization; they were
not used as the new expected totals. No test files or framework were added.

## Client compatibility and gameplay smoke check

`AwardObserver` already loads the complete embedded `awards.csv` catalog and
reports its zero-based index plus 200 for plants and animals alike. There is no
plant filter to remove. `LocationChecks.FlushAsync()` intersects queued IDs with
the connected slot's `AllLocations` before sending, so old seeds do not receive
plant checks. Acknowledgments remove pending checks; unacknowledged checks remain
queued across reconnects. Save imports and duplicate award commits still use the
existing observer path. No client change was necessary. Pending observations
remain process-local, as before.

No live game/server session was run. Manual smoke checklist:

- On a new seed, grow an ordinary plant without fertilizer; verify one AP check
  and reward, then repeat the award and confirm no duplicate reward.
- Earn a native bonus growth award with compatible shop fertilizer and with
  Cocoadile Tears; check an actual tree's separate native bonus stages as well.
- Grow Water Lily, Watercress and Bullrush with Ponds available; confirm their
  award checks and existing aquatic flower uses still work.
- Earn a plant and a piñata award while disconnected, reconnect, and confirm
  acknowledgments clear the checks without duplicate rewards.
- Save/reload and reconnect after earning awards; confirm checked locations stay
  checked. Connect an older seed and confirm plant awards submit no unknown IDs
  while piñata awards continue to report.

## Existing defects addressed

- Added missing package initializers so ZIP imports can load `logic` subpackages.
- Gave resident, unique-Flutterscotch, and Arctic event locations distinct names;
  their previous duplicates collided in Archipelago's location lookup cache.
- Connected the existing Arfur helper event factory, enabling Weedlings/Watchlings.
- Corrected deterministic identifiers: `Jack 'o' Lanterns` to `Jack 'o' Lantern`,
  `Bird of Paradises` to `Bird of Paradise Seeds`, `Blueberry Seeds` to
  `Blueberry Bush Seeds`, `Orange Seeds` to `Orange Tree Seeds`, and
  `Holly Berry Seeds` to `Holly Bush Seeds` in their existing rules/helpers.
- Preserved the public item catalog's existing display-name behavior and item IDs;
  fertilizer capability creation specifically uses native identities to recover Orange.

No remaining identifier or reachability defects blocked these checks. Other species
requirements retain their existing gameplay abstractions and `Ownable()` alternatives;
they were not audited against every native predicate or broadly rewritten.
