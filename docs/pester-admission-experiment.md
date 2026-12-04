# Professor Pester admission experiment

This opt-in experiment adds one C# entry patch at `0x823F8748`. It denies tag403 before the native Ruffian controller allocates a visit. Every other tag, and every call with suppression disabled, executes the original once. No guest pointer is retained. Pending visits, active actors, cinematic requests, journal flags, requirements and levels are not modified.

Use a fresh normal-mode AP profile. This patch cannot undo a Pester already queued or active before it starts.

## Build, install and enable

From the repository root, build without automatic installation and run the callback checks:

```powershell
dotnet build client/VivaAP.Client/VivaAP.Client.csproj -c Release -p:VivaApGameDir="$PWD\artifacts\pester-build"
dotnet run --project client/tests/VivaAP.Pester.Tests -c Release
```

With ReTiP closed, back up the installed managed files and deploy using the existing build target (the existing native bridge needs no change):

```powershell
$backup = Join-Path $PWD (".research\pester\managed-backup-" + (Get-Date -Format yyyyMMdd-HHmmss))
Copy-Item -LiteralPath 'X:\Programs\TiP\mods\VivaAP\managed' -Destination $backup -Recurse
dotnet build client/VivaAP.Client/VivaAP.Client.csproj -c Release -p:VivaApGameDir='X:\Programs\TiP'
```

In the PowerShell session from which you start your usual Archipelago launcher:

```powershell
$env:VIVAAP_EXPERIMENT_SUPPRESS_PESTER = '1'
# Start your usual AP launcher from this session, then launch TiP with a fresh AP patch/profile.
```

Close any previously running launcher first so the new launcher inherits this variable. Keep using the normal launcher-provided AP and save-root configuration. This experiment does not need a special AP item or a server connection to enforce admission once startup succeeds.

The toggle is read once at managed startup. Unset, empty or `0` means disabled; `1` means enabled; any other value rejects managed startup. Restart ReTiP to change it. The entry remains registered in disabled mode and passes all calls through. Denial count starts at zero each process and continues across garden changes.

## Evidence so far

- Debug and Release managed builds pass (four existing CS8618 warnings).
- 49,164 production callback cases pass using the actual patch, base Patch and PatchContext with simulated interop. Includes tags0..4095 and uint.MaxValue, six visit types, both toggle states, counts, log fields and recovery without a second original call. Additional logging-failure, original-exception and toggle checks pass. This does not execute native game code.
- **Actual native registration passes:** isolated launches of a byte-identical copy of the installed executable, using its installed bridge, registered the complete 27-entry patch set before guest gameplay. Debug enabled and Release disabled both emitted the successful registration marker. No installed mod files or existing saves were changed by these launches. Research logs: `.research/pester/implementation/registration-enabled.log` and `registration-disabled.log`.
- **Gameplay validation pending:** no garden was entered, no natural403 callback was observed, and no introduction/journal/save/ordinary-Ruffian gameplay result is claimed.

The tested executable SHA256 is `7F9BA911BA83B592F7AAAC6CA173C595543162B9DC97C6686374E94472E5741D`. Runtime registration, rather than this hash alone, determines whether a launch can install the hook.

## Manual runtime procedure

1. **Installation:** in the current ReTiP log, require `[PesterAdmission] Registered entry=823F8748 suppression=enabled deniedTotal=0` after `Activated 27 managed entry patches.` That marker is emitted only after the native registration API succeeds. A missing marker, disabled marker, managed-startup failure or hook installation error invalidates the run.
2. **Baseline:** enter a fresh normal garden before Pester eligibility. Record the selected profile/garden and Pester journal stat AA1 (normally0). Naturally progress until ordinary Ruffians have appeared and garden value exceeds20,000. The traced random scheduler uses garden value, not the Professor approach asset's level30 threshold.
3. **Actual denial:** wait through natural daily scheduling opportunities, configured around10:00 game time. Require a real line such as `[PesterAdmission] Denied tag=403 visitType=1 deniedTotal=1`. Repeated denials must increase the count. No appearance on its own is insufficient evidence: the RNG may not have requested a visit. Do not use a forced spawn/trap or a fabricated callback as a natural denial.
4. **Introduction/history:** after the denied attempt, confirm the Professor first-visit cinematic/dialogue never appears and AA1 equals its baseline. The opening story and unrelated cinematics remain separate. Repeat AA1 observations before/after multiple denied opportunities; record the log and sample outputs.
5. **Controls:** allow ordinary Ruffians to introduce themselves, appear, enter, act and leave. Their admission tags390..393 must remain native. Confirm ordinary level/shop progression as a control. No denial logs for those tags should occur.
6. **Persistence:** save normally, reload, and switch to another garden and back. Re-observe AA1, wait for a new natural denied request, and confirm the cumulative counter continues in the same process (a full restart resets it). Do not reuse guest pointers between samples.
7. **Disable:** exit ReTiP, set `$env:VIVAAP_EXPERIMENT_SUPPRESS_PESTER='0'` in the launcher's parent session, restart the launcher/game, and require the disabled registration marker. Above the native scheduling threshold, wait for vanilla Pester behavior to resume, including introduction if still unseen. A denied request was never queued, so resumption depends on a later native roll. Use only the disposable experiment profile for this step.

## Optional independent journal observation

The research workspace includes an external, read-only observer using the existing process reader. It installs no hooks and calls no guest function. With exactly one ReTiP process and the normal garden idle, from the repository root:

```powershell
powershell.exe -NoProfile -File .research/pester/implementation/Read-PesterJournal.ps1
```

It resolves the current player/stat bank each time, checks initialized AA1 bank/width metadata, reads the live bit offset and packed byte, and checks pointer stability. Its separate `[PesterJournalObserver]` line reports `stat=0AA1 value=0/1`. These are non-atomic samples; discard errors or changing identities and repeat while idle. This observer has been syntax-checked, but has not been validated against a live garden. The Journal UI is an additional visual check, not proof of the packed bit by itself.

Keep observed gameplay results separate from automated callback checks and native registration logs. Report the first denied request, before/after AA1 values, ordinary Ruffian behavior, reload/switch results and disabled-mode outcome.
