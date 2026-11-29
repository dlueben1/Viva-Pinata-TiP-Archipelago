# XP and Gardener Level logic

The APWorld models **837 distinct native awards worth 10,718 XP**. XP is a logical
progression resource; this change does not alter the C# client or native gameplay.
All existing 723 animal checks and their IDs remain enabled for every goal.

## Accounting

| Native award category | Awards | XP | Treatment |
| --- | ---: | ---: | --- |
| Non-legendary animals, including Sours | 723 | 9,564 | Existing randomized award checks |
| Plant and tree growth | 47 | 578 | Internal award events |
| Plant and tree fertilization | 67 | 576 | Internal award events |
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
The existing animal location generator populates it without changing IDs. Plant
names use the actual generated seed item mapping, including the sole native
subject alias `birdofparadise -> Seed_birdofparadiseplant`.

Each modeled award has one hidden `XP - <award location>` event whose Rule Builder
rule is `CanReachLocation(<award location>)`. Its locked progression item is one
of `2 XP`, `4 XP`, `8 XP`, `16 XP`, `32 XP`, `64 XP`, or `100 XP`. Internal locations
and items have no network IDs and consume no randomized slots. Animal XP inherits
the complete existing award rule, including accessories and universal rules.

Plants have hidden award events separate from their XP events. A future randomized
plant check can replace its award event at the same logical name; the existing XP
event remains the sole XP source. Growth requires its seed; Water Lily and
Watercress also require Ponds. Ordinary plants keep one full-fertilization award;
trees and bushes retain their three independent bonus awards and XP values.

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

Build and run against the installed Archipelago core with its matching Python:

```powershell
.\build_world.ps1
py -3.13 tests/run_xp.py --archipelago C:/ProgramData/Archipelago -v
```

The runner can also take an Archipelago source checkout. With an installation, it
uses the actual shipped Python modules and the built `.apworld`, while limiting
world discovery to TiP. It does not replace CollectionState, rules, sweeping, or
fill with mocks. It does not install anything into Archipelago.

The suite covers catalog reconciliation, event uniqueness and repeat sweeping,
blocked species, seed/accessory receipts, all level boundaries through 196,
mixed XP values, rule serialization and caching, tools/helpers/fertilizers,
award-to-XP-to-tool-to-award feedback, circular XP, fixed network IDs and item
slots, higher-level species under a low goal, impossible goals, and the complete
10,718-XP full-inventory closure. Boundary checks use adjacent attainable even XP
totals and also check odd XP requirements without fractional item counts.

Nine installed-core generation/fill/playthrough cases use goals **2, 20, 30** and
seeds **1, 7, 42**. Each fills every randomized slot and reaches the completion
condition by collecting actual filled locations in successive spheres. Network
location counts are respectively **724, 742, 752**. These are Python integration
checks, not an execution of the frozen generator UI or a game/client session.

Final run: **19 tests passed in 97.989 seconds**, including all nine generation
cases. Every completed playthrough reaches exactly **10,718 XP**, with zero
remaining randomized locations. The archive passed its ZIP integrity check and
contains both bundled progression datasets. `git diff --check` passed.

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
