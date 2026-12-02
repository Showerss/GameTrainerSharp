# GameTrainerSharp v1.1 — Pre-Written Subagent Prompts

Branch: `v1.1`
Plan: `docs/superpowers/plans/2026-12-02-v1-1-gameboy-snake.md`
Spec: `docs/superpowers/specs/2026-12-02-v1-1-gameboy-snake-design.md`

This file locks down the exact prompts we will send to every implementer and reviewer subagent **before** execution starts, to prevent AI drift across tasks.

## How This Runs
- **Branch:** `v1.1` (isolated from `main` / `v1.0.0`).
- **Per task (Tasks 1–8):**
  1. Extract the task's exact brief file from the plan (`task-N-brief.md`).
  2. Dispatch a fresh **Implementer** subagent with that task's prompt below.
  3. Generate the exact git diff package (`BASE..HEAD`) and dispatch a fresh **Task Reviewer** subagent (spec compliance + code quality).
  4. Fix any Critical/Important findings before moving to the next task.
- **After Task 8:** Dispatch one **Final Whole-Branch Reviewer** on the most capable model to check the entire `main..v1.1` diff.

---

## Shared Global Constraints (Passed Verbatim to Every Reviewer)

```text
- Target .NET 10 (net10.0), functional core / imperative shell style, XML doc comments (/// <summary>) on every public type and member.
- Zero breaking changes to v1.0 GridWorld (v1 command, CatalogStore format, and all 232 existing tests must continue to pass).
- MIT-compatible licensing only: use SameBoy (MIT, built-in open-source boot ROMs), never GPL cores (e.g., Gambatte) or copyrighted Nintendo BIOS/ROMs.
- All unit tests run fast (<5s) against an in-memory FakeGameBoyCore so dotnet test succeeds on Windows and Ubuntu CI without requiring a downloaded native core.
- All operational failures (missing/corrupt core, missing/invalid ROM, save-state failure, invalid RAM read, concurrent libretro instance) must throw via ErrorDiagnostic with stable ErrorCodes.
- Pixel-only v1.1 scope: gb-snake trains in Visual modality (4x36x40 stacked frames) using minimal WRAM reads for score and game-over; RAM-based Vector coaching is deferred to v1.2.
- Qualification bar: 5-seed Visual/Scratch run on gb-snake reaches aggregate mean apples >= 3.0 and strictly > 3x uniform-random baseline within a ~5-15 minute CPU budget.
- Every version includes a dedicated 3Blue1Brown-styled UML class diagram + sequence diagram highlighting New / Updated / Unchanged components.
```

---

## Shared Implementer Rules (Included in Every Implementer Prompt)

Every implementer prompt below includes these fixed rules:
- **Read your task brief first** — it is your single source of truth for exact names, types, values, and tests.
- **Follow TDD** — write failing test (RED), run it, implement minimal code (GREEN), run focused tests, then run `dotnet test --verbosity minimal` once before committing.
- **Do not dispatch subagents** — do all work yourself; never spawn helpers or reviewers (the controller dispatches a fresh reviewer after you report).
- **Do not touch v1.0 GridWorld behavior** — all 232 existing tests must stay green.
- **Write full report** to `<workspace>/task-N-report.md` (changes, TDD RED/GREEN output, files changed, self-review, concerns) and reply with **under 15 lines**: Status (`DONE` | `DONE_WITH_CONCERNS` | `BLOCKED` | `NEEDS_CONTEXT`), commits, one-line test summary, concerns, and report path.

---

## Implementer Prompts (Tasks 1–8)

### Task 1 — Non-Breaking Core & Trainer Extensions
- **Role / Tier:** Standard model (touches `Core` + `Brain` PPO algorithm)
- **Brief:** `<workspace>/task-1-brief.md` | **Report:** `<workspace>/task-1-report.md`

```text
You are implementing Task 1: Non-Breaking Core & Trainer Extensions.

Read your task brief first: <workspace>/task-1-brief.md
It is your requirements, with the exact values, types, and test assertions to use verbatim.

## Context
This is the first task of v1.1 (Game Boy emulator backend + Snake) on branch `v1.1` in C:\Users\phill\IdeaProjects\GameTrainerSharp.
Today, `GenerationalPpoTrainer` treats `outcome.Terminated` as "reached goal" (true for GridWorld, backwards for Snake where termination means death). Task 1 adds `StepOutcome.ReachedGoal` / `IsGoal` (defaulting to `Terminated` so v1.0 GridWorld is untouched), adds `ErrorCodes.Gb*` constants, and adds opt-in GAE, minibatching, and gradient clipping to `TrainingConfig` / `GenerationalPpoTrainer` with v1.0-compatible defaults.

## Rules
- Follow the Shared Implementer Rules (TDD, no subagents, XML doc comments on public members, run `dotnet test --verbosity minimal` before committing).
- Commit with Co-authored-by trailer.
- Write full report to <workspace>/task-1-report.md and return only the short (<15 line) status block.
```

---

### Task 2 — `GameTrainer.GameBoy` Project, `IGameBoyCore`, and Pure `FramePreprocessor`
- **Role / Tier:** Fast/standard model (new library scaffold + pure functional image downsampler)
- **Brief:** `<workspace>/task-2-brief.md` | **Report:** `<workspace>/task-2-report.md`

```text
You are implementing Task 2: GameTrainer.GameBoy Project, IGameBoyCore, and Pure FramePreprocessor.

Read your task brief first: <workspace>/task-2-brief.md
It is your requirements, with the exact values, types, and test assertions to use verbatim.

## Context
Task 1 added `StepOutcome.IsGoal` and `ErrorCodes.Gb*`. Task 2 creates the new `src/GameTrainer.GameBoy` project (wired into `GameTrainerSharp.slnx` and `tests/GameTrainer.Tests`), defines the `GameBoyButtons` enum and `IGameBoyCore` interface, implements the pure `FramePreprocessor` (160x144 RGB24 -> 4x36x40 stacked normalized grayscale `VisualFrame`), and adds the `FakeGameBoyCore` test double used by all subsequent unit tests.

## Rules
- Follow the Shared Implementer Rules (TDD, no subagents, XML doc comments on public members, run `dotnet test --verbosity minimal` before committing).
- Keep `FramePreprocessor` pure functional with no native dependencies.
- Commit with Co-authored-by trailer.
- Write full report to <workspace>/task-2-report.md and return only the short (<15 line) status block.
```

---

### Task 3 — `GameBoyGameProfile` & `GameBoyEnvironment`
- **Role / Tier:** Standard model (environment lifecycle, save-state reset, WRAM reward/starvation)
- **Brief:** `<workspace>/task-3-brief.md` | **Report:** `<workspace>/task-3-report.md`

```text
You are implementing Task 3: GameBoyGameProfile & GameBoyEnvironment.

Read your task brief first: <workspace>/task-3-brief.md
It is your requirements, with the exact values, types, and test assertions to use verbatim.

## Context
Task 2 created `GameTrainer.GameBoy` with `IGameBoyCore`, `GameBoyButtons`, `FramePreprocessor`, and `FakeGameBoyCore`. Task 3 builds the reusable `GameBoyGameProfile` data record and `GameBoyEnvironment : IGameEnvironment, IDisposable` adapter—handling boot-to-gameplay save-state capture, instant `LoadState` resets with RNG jitter frames, frame-skip stepping, WRAM delta rewards, starvation/max-step truncation, and structured `ErrorDiagnostic` wrapping (`GbSaveStateFailed`, `GbMemoryReadFailed`).

## Rules
- Follow the Shared Implementer Rules (TDD, no subagents, XML doc comments on public members, run `dotnet test --verbosity minimal` before committing).
- All unit tests must run fast against `FakeGameBoyCore`.
- Commit with Co-authored-by trailer.
- Write full report to <workspace>/task-3-report.md and return only the short (<15 line) status block.
```

---

### Task 4 — Thin C# P/Invoke `LibretroGameBoyCore` (`SameBoy` Host)
- **Role / Tier:** High-capability / standard model (native C ABI P/Invoke, delegate pinning, memory safety)
- **Brief:** `<workspace>/task-4-brief.md` | **Report:** `<workspace>/task-4-report.md`

```text
You are implementing Task 4: Thin C# P/Invoke LibretroGameBoyCore (SameBoy Host).

Read your task brief first: <workspace>/task-4-brief.md
It is your requirements, with the exact values, types, and test assertions to use verbatim.

## Context
Tasks 2–3 defined `IGameBoyCore` and `GameBoyEnvironment`. Task 4 implements `LibretroNative.cs` and `LibretroGameBoyCore : IGameBoyCore` using `NativeLibrary.Load` and pinned libretro C callbacks so GameTrainerSharp can run the MIT-licensed `sameboy_libretro` core headless on Windows x64 and Linux x64. Include `LibretroPixelConverter` (XRGB8888 & RGB565 -> RGB24 with pitch support), clean `GbCoreLoadFailed` errors for missing/corrupt binaries, and an `Interlocked` single-instance guard throwing `GbConcurrentInstance`.

## Rules
- Follow the Shared Implementer Rules (TDD, no subagents, XML doc comments on public members, run `dotnet test --verbosity minimal` before committing).
- Unit tests must pass without a downloaded native core binary.
- Commit with Co-authored-by trailer.
- Write full report to <workspace>/task-4-report.md and return only the short (<15 line) status block.
```

---

### Task 5 — MIT Snake ROM, `GbSnakeProfile`, `GbSnakeDescriptor`, and `scripts/setup-gameboy.ps1`
- **Role / Tier:** Standard model (ROM verification, WRAM map, PowerShell setup script)
- **Brief:** `<workspace>/task-5-brief.md` | **Report:** `<workspace>/task-5-report.md`

```text
You are implementing Task 5: MIT Snake ROM, GbSnakeProfile, GbSnakeDescriptor, and scripts/setup-gameboy.ps1.

Read your task brief first: <workspace>/task-5-brief.md
It is your requirements, with the exact values, types, and test assertions to use verbatim.

## Context
Tasks 2–4 built the reusable Game Boy host (`LibretroGameBoyCore`, `GameBoyEnvironment`). Task 5 adds our first emulated game: vendor the MIT-licensed Game Boy Snake ROM (`roms/gb-snake/snake.gb` + `LICENSE` + `README.md` with source, SHA-256, and verified WRAM offsets), add `scripts/setup-gameboy.ps1` (pinned `sameboy_libretro` + MIT license + SHA-256 verification into `artifacts/emulators/sameboy/`), and implement `GbSnakeProfile`, `GbSnakeDescriptor`, and `GameBoyGames`.

## Rules
- Follow the Shared Implementer Rules (TDD, no subagents, XML doc comments on public members, run `dotnet test --verbosity minimal` before committing).
- Never vendor or download GPL cores or copyrighted Nintendo BIOS/ROMs.
- Verify the real ROM + real SameBoy core smoke test passes after running `scripts/setup-gameboy.ps1`, while keeping `dotnet test` green when the native core is absent.
- Commit with Co-authored-by trailer.
- Write full report to <workspace>/task-5-report.md and return only the short (<15 line) status block.
```

---

### Task 6 — Runner & GUI Registration + `v1.1` Snake Benchmark & Offline Playback
- **Role / Tier:** Standard model (CLI wiring, GUI discovery, benchmark report + offline HTML canvas playback)
- **Brief:** `<workspace>/task-6-brief.md` | **Report:** `<workspace>/task-6-report.md`

```text
You are implementing Task 6: Runner & GUI Registration + v1.1 Snake Benchmark & Offline Playback.

Read your task brief first: <workspace>/task-6-brief.md
It is your requirements, with the exact values, types, and test assertions to use verbatim.

## Context
Task 5 added `GbSnakeDescriptor` and `GameBoyGames`. Task 6 wires `GameTrainer.GameBoy` into `GameTrainer.Runner` (`--game gb-snake`, `--rom`, `--core`, and the `v1.1` 5-seed qualification command in `V11SnakeCommand.cs` mirroring `V1Command.cs`) and `GameTrainer.Gui` (so saved `gb-snake` runs, charts, and logs show up in the Win2000 observatory). `V11SnakeCommand` writes `report.json`, offline `playback.html` with actual Snake frames, and catalog runs without overwriting existing versions.

## Rules
- Follow the Shared Implementer Rules (TDD, no subagents, XML doc comments on public members, run `dotnet test --verbosity minimal` before committing).
- Do not break `v1` GridWorld command or existing GUI behavior.
- Commit with Co-authored-by trailer.
- Write full report to <workspace>/task-6-report.md and return only the short (<15 line) status block.
```

---

### Task 7 — Real-Core Qualification Run & Verification
- **Role / Tier:** Standard model (empirical verification + bounded hyperparameter/frame-skip tuning)
- **Brief:** `<workspace>/task-7-brief.md` | **Report:** `<workspace>/task-7-report.md`

```text
You are implementing Task 7: Real-Core Qualification Run & Verification.

Read your task brief first: <workspace>/task-7-brief.md
It is your requirements, with the exact values, types, and test assertions to use verbatim.

## Context
Tasks 1–6 built and unit-tested the entire Game Boy Snake pipeline. Task 7 runs the real `sameboy_libretro` core + `roms/gb-snake/snake.gb` end-to-end: first a 100-episode smoke check, then the full 5-seed `v1.1` qualification run on CPU (~5–15 min budget, target >= 3.0 mean apples and > 3x uniform-random baseline), verifying `artifacts/benchmarks/v1.1/report.json`, `playback.html`, and `dotnet test --configuration Release`.

## Rules
- Follow the Shared Implementer Rules (no subagents, zero v1.0 breakage).
- Only tune `GbSnakeProfile` / `V11SnakeCommand` defaults if needed to clear the qualification bar cleanly; record exact observed numbers in your report.
- Commit any tuning changes with Co-authored-by trailer (never commit ignored `artifacts/`).
- Write full report to <workspace>/task-7-report.md and return only the short (<15 line) status block.
```

---

### Task 8 — 3Blue1Brown-Style v1.1 UML & Sequence Diagrams + Docs Update
- **Role / Tier:** Standard model (visual SVG/HTML diagramming + plain-English docs)
- **Brief:** `<workspace>/task-8-brief.md` | **Report:** `<workspace>/task-8-report.md`

```text
You are implementing Task 8: 3Blue1Brown-Style v1.1 UML & Sequence Diagrams + Docs Update.

Read your task brief first: <workspace>/task-8-brief.md
It is your requirements, with the exact values, types, and test assertions to use verbatim.

## Context
Tasks 1–7 delivered and qualified v1.1 Game Boy Snake. Task 8 creates the standalone dark-theme 3Blue1Brown-styled visual guide at `docs/diagrams/v1.1-gameboy-snake.html` (offline SVG UML class diagram + step-by-step sequence diagram with color-coded New / Updated / Unchanged legend on `#0f172a` navy canvas with `#58c4dd` blue, `#83c167` teal/green, `#f0ac5f` gold and plain-English captions) and updates `README.md`, `docs/walkthrough.md`, and `docs/TURNOVER.md` with the recorded v1.1 results and links.

## Rules
- Follow the Shared Implementer Rules (no subagents, run `dotnet test --verbosity minimal` before committing).
- Keep all captions and doc updates short, clear, and plain English.
- Commit with Co-authored-by trailer.
- Write full report to <workspace>/task-8-report.md and return only the short (<15 line) status block.
```

---

## Per-Task Reviewer Prompt (Dispatched After Every Task 1–8)
- **Role / Tier:** Mid-to-high tier model (scaled to diff risk; high tier for Task 1 PPO and Task 4 P/Invoke)

```text
You are reviewing Task N's implementation: first whether it matches its requirements (spec compliance), then whether it is well-built (code quality). Read-only review; do not mutate files or git state, and do not spawn subagents.

## Inputs
- Task brief: <workspace>/task-N-brief.md
- Implementer report: <workspace>/task-N-report.md (treat as unverified claims; check against the diff)
- Diff package: <workspace>/task-N-review.diff (Base: <BASE_SHA> .. Head: <HEAD_SHA>)
- Global constraints: [Shared Global Constraints block above, verbatim]

## Verdicts Required
1. Spec Compliance: ✅ Spec compliant | ❌ Issues found (Missing / Extra / Misunderstood, with file:line) + any ⚠️ Cannot verify from diff items.
2. Code Quality: Strengths + Issues categorized as Critical / Important / Minor (with file:line).
3. Assessment: Task quality [Approved | Needs fixes] + 1-2 sentence reasoning.
```

---

## Final Whole-Branch Reviewer Prompt (Dispatched Once After Task 8)
- **Role / Tier:** Most capable available model

```text
You are performing the final whole-branch review of branch `v1.1` against `main` (`main..HEAD`) before release. Read-only review; do not mutate files or spawn subagents.

## Inputs
- Design spec: docs/superpowers/specs/2026-12-02-v1-1-gameboy-snake-design.md
- Implementation plan: docs/superpowers/plans/2026-12-02-v1-1-gameboy-snake.md
- Full branch diff: <workspace>/final-review.diff

## Focus
Verify end-to-end coherence across all 8 tasks:
- Every spec goal, global constraint, and Review Focus failure mode is genuinely covered and tested.
- Zero regressions to v1.0 GridWorld, MIT-only licensing compliance, P/Invoke memory/lifetime safety, and accurate 3Blue1Brown UML/sequence diagrams matching the actual implemented classes and call flow.
- Return categorized findings (Critical / Important / Minor with file:line) and a clear Merge-Ready / Needs-Fixes verdict.
```
