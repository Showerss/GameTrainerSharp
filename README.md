# GameTrainerSharp

**Generational reinforcement learning game trainer in C# — teach a fast vector brain first, then coach and transplant its decision weights into visual brains, tracked in a classic Windows 2000 Avalonia observatory.**

## Version 1: Train, Save, Watch

Requires the .NET 10 SDK or newer. Run from this checkout's root:

```powershell
dotnet run --project .\src\GameTrainer.Runner --configuration Release -- v1
Start-Process .\artifacts\benchmarks\v1.0\playback.html
dotnet run --project .\src\GameTrainer.Gui --configuration Release
```

The `v1` command trains five independent **visual-from-scratch** policies on
random-start GridWorld: 5x5 cells, a center goal, and a 25-step limit. The policy
sees only 3x20x20 rendered pixels, not coordinates or a teacher. Each seed trains
for 2,000 episodes, saves its weights, then reloads them into a fresh policy for
240 separate evaluation episodes covering every non-goal start ten times.

**Recorded v1.0 result: 100% goals for all five seeds (1,200/1,200), versus
54.17% for uniform-random play.** This qualifies the 95% aggregate target on this
small, fixed game; it is not a claim about unseen mazes or desktop games.

Artifacts stay in this checkout's ignored `artifacts` directory:

- `benchmarks\v1.0\report.json`: configuration, seeds, per-start scores, timings,
  baseline, and the aggregate qualification result.
- `benchmarks\v1.0\playback.html`: offline play/pause/replay of the first three
  evaluation episodes from seed 1, including actual frames, actions, and outcomes.
- `runs\gridworld-random\v1.0-seed-1\` through `v1.0-seed-5\`: `model.pt`,
  `metrics.jsonl`, and `training.log`, also visible in the existing dashboard.

Existing runs are never overwritten. To repeat the experiment, choose a new name:

```powershell
dotnet run --project .\src\GameTrainer.Runner --configuration Release -- v1 --version v1-repeat
# Optional short smoke run; completion does not imply qualification.
dotnet run --project .\src\GameTrainer.Runner --configuration Release -- v1 --version smoke-repeat --episodes 100
```

`--catalog <directory>` selects a different artifact location; the dashboard uses
the default checkout-local catalog. Exit code `0` means all five evaluations
completed and the aggregate reached 95%, `2` means the completed experiment missed
the target, and `1` means invalid options or an operational failure. Partial
reports and completed checkpoints remain available after a failure. Seeds and
the one-thread CPU setting are recorded; exact results can vary across runtime,
hardware, or native-library versions.

## Portable Windows x64 candidate

The packaging script constructs **`1.0.0-rc.1`, not a final release**. It does not
publish applications or establish native-runtime, GUI, fresh-machine or legal
signoff. Self-contained publishing and native execution belong to Task 3.

For that later task, use the .NET 10 SDK and empty, separate publish directories:

```powershell
dotnet publish .\src\GameTrainer.Gui\GameTrainer.Gui.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false -o .\artifacts\publish\gui
dotnet publish .\src\GameTrainer.Runner\GameTrainer.Runner.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false -o .\artifacts\publish\runner
```

Once those inputs exist, construct a candidate using Windows PowerShell:

```powershell
powershell -NoProfile -File .\scripts\package-v1.ps1
# Optional bounded inputs/output and a new safe semantic version:
.\scripts\package-v1.ps1 -Version 1.0.0-rc.2 -PublishedDirectory .\artifacts\publish -DemoDirectory .\artifacts -OutputDirectory .\artifacts\releases
# Executable packaging tests; no Pester or package installation:
powershell -NoProfile -File .\tests\package-v1.Tests.ps1
```

Defaults resolve from the script's repository root, not the caller's directory.
The script validates the existing passing, finite five-seed `v1.0` report,
catalog and checkpoint/metrics/log files before creating output. Only those five
qualified models and their report/playback are bundled; smoke runs are excluded.
Source evidence stays unchanged. Copied catalog paths retain their relative
values; copied report/playback checkpoints become package-relative `data\runs\...`.
Published `gui` and `runner` trees are copied without source/build intermediates.

`artifacts\releases` receives `GameTrainerSharp-<Version>-win-x64.zip`,
`.zip.sha256`, `.manifest.json`, and the constructed root folder. Occupied
identities and unsafe input/output overlaps are rejected without overwrite.
Construction errors may leave a reserved partial folder; inspect it and choose
a fresh identity rather than deleting evidence indiscriminately. ZIP entry order
and timestamps are fixed; byte-for-byte repeatability assumes identical input
bytes, source status, local metadata and the same PowerShell/.NET ZIP runtime.
The manifest records the source commit, dirty-source status and pending gates.

Verify the ZIP's SHA-256 against its adjacent checksum, then extract the **entire
root folder** into a user-writable location on Windows x64:

- Double-click `Launch-Gui.cmd`: explicitly selects the adjacent `data` catalog.
- Double-click `Train-GridWorld.cmd`: enter a fresh validated run name; it writes
  new five-seed experiments into that same `data`, never the qualified demo.
- Double-click `Playback.cmd`: opens the copied offline demo HTML in your browser.

Keep the entire folder together when relocating it. The intended Task 3 build
requires neither an SDK nor administrator rights on the target. Launchers use
built-in Windows PowerShell without execution-policy bypass. If downloaded files
are blocked, review them and use Properties > Unblock only if permitted by local
policy; `INSTALL.txt` also provides direct application commands.

Task 3 observed the actual extracted runner loading `VCRUNTIME140.dll`,
`VCRUNTIME140_1.dll` and `MSVCP140.dll` from Windows `System32`. **.NET
self-contained does not prove VC++ independence.** Fresh-host/native-prerequisite
signoff remains pending: determine and verify the supported VC++ prerequisites
on a genuinely fresh host before claiming portable operation. The packaging
script does not copy system DLLs, install prerequisites or download/bundle a
redistributable installer.

`third-party\dependencies.json` inventories existing local package assets and
published dependency metadata, public license expressions/URLs, available copied
license/notice texts, and explicit missing/unknown-material gaps. This is **not
legal clearance**; it may include build-only or other-platform dependencies.
Published runtimeconfig `includedFrameworks` identifies the actual self-contained
.NET runtime version; matching assets `downloadDependencies` and local NuGet
runtime packs supply available `LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT`.
Missing/unmatched runtime metadata/material remains explicitly flagged.
Managed packages without local notice text can use the offline, exact-version
fallback in `licenses\curated-notices.json`. Its upstream text is retained verbatim;
the builder rejects unsafe paths, empty/missing text, unpinned sources, duplicate
mappings and SHA-256 mismatches before writing output. Collected fallback files,
immutable source URLs/commits, mapping evidence and hashes appear in the inventory;
notice availability is separate from legal approval. Unknown versions do not
inherit notices. MicroCom.Runtime 0.11.0 remains unresolved: its nuspec lacks a
source commit, and current upstream master is not exact-version evidence.
`licenses\native-supplements.json` adds exact-version native release-source notices
without replacing supplier notices, plus the pinned libgifcodec source archive,
its license and full MPL 1.1 for Skia 2.88.6/2.88.9. All artifacts are hash-validated
and copied offline. `supplementProvenance` and package-local
`third-party\native-review.json` distinguish source pins from package binary hashes;
they do **not** prove exact binary corresponding source or select a whole-project
license. Unknown versions inherit no supplements. Legal clearance remains pending.
Obtain supplier evidence for Skia's final GN/link configuration and mozzconf.h,
PyTorch's actual Windows environment/build lock (libuv, Intel OpenMP and embedded
dependencies), and ANGLE's source/package version mismatch before release review.
Missing/corrupt source artifacts fail packaging validation; binary hash mismatches
remain explicit provenance gaps. Do not substitute LLVM terms for Intel OpenMP.
Run `powershell -NoProfile -File .\tests\package-v1.Tests.ps1 -Case licenses`
for extracted-ZIP notice/provenance and rejection tests. Collected
.NET and native Torch/Skia notices still require reconciliation with the actual
shipped runtime and legal review. The earlier dependency advisory check found no known
vulnerable packages, not a complete security audit.

`SIGNOFF-CHECKLIST.txt` leaves GUI selection/models/graphs/logs/refresh/resize/
restart, corrupt/unwritable startup diagnostics, a genuinely fresh host without
the SDK, legal clearance, a final reviewed commit and final naming/signing as
explicit pending gates. Fixture application files used by packaging tests prove
copy/JSON/ZIP behavior only, not native application execution.

## Architecture

- **Functional core** — game rules, rewards, spawner strategies, and dual vector/visual state projections are pure functions over immutable records (`GridWorldRules.Step`, `GridState`).
- **Two-layer dual-modal contract** — games keep strongly-typed enums (`Move`) internally while exposing `IGameEnvironment` at the boundary with discrete `int` actions (`0..ActionCount-1`), `GetVectorObservation()`, and `GetVisualObservation()` on the same tick.
- **Generational Brain (`GameTrainer.Brain`)** — TorchSharp policies split into a modality-specific encoder (`VectorEncoder` or `VisualEncoder`) and a shared 64-dim `DecisionHead`, supporting:
  1. `Scratch`: Pure PPO trial-and-error (`Parent = None`)
  2. `Coach`: Side-by-side action probability distillation from a frozen parent model with decaying guidance $\lambda(t)$
  3. `CoachAndCopyHead`: Direct `DecisionHead` weight transplantation from parent to child + decaying coaching
- **Observatory Dashboard (`GameTrainer.Gui`)** — Cross-platform Avalonia UI desktop dashboard (Windows 2000 classic aesthetic) reading from the local `artifacts/` catalog store (`catalog.json`, `metrics.jsonl`, `training.log`, `model.pt`).

See [docs/design-plan.md](docs/design-plan.md) for the full architectural blueprint.

## Layout

```text
src/
  GameTrainer.Core/    IGameEnvironment, IGameDescriptor, EnvironmentSpec, CatalogStore
  GameTrainer.Games/   GridWorld (pure rules, spawners, vector + 3x20x20 visual renderer)
  GameTrainer.Brain/   TorchSharp VectorEncoder, VisualEncoder, DecisionHead, GenerationalPpoTrainer
  GameTrainer.Runner/  CLI trainer & baseline runner writing to CatalogStore
  GameTrainer.Gui/     Windows 2000-styled Avalonia UI Observatory Dashboard
tests/
  GameTrainer.Tests/   xUnit test suite
```

## Run It

```powershell
# Run all unit and integration tests
dotnet test

# 1. Train Generation 1 (Vector Teacher) from scratch
dotnet run --project .\src\GameTrainer.Runner -- --game gridworld --version v1.0 --modality Vector --mode Scratch --episodes 120

# 2. Train Generation 2 (Visual Student) coached by v1.0 + DecisionHead weight transplant
dotnet run --project .\src\GameTrainer.Runner -- --game gridworld --version v2.0 --modality Visual --mode CoachAndCopyHead --parent v1.0 --episodes 120

# 3. Launch the Windows 2000 Avalonia Observatory Dashboard
dotnet run --project .\src\GameTrainer.Gui

# Legacy random-policy baselines
dotnet run --project .\src\GameTrainer.Runner -- baseline
dotnet run --project .\src\GameTrainer.Runner -- gridworld-vision
```

## License

MIT — see [LICENSE](LICENSE).
