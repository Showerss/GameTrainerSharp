# LibreMines Live Environment Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make LibreMines Easy reliably observable, controllable, resettable, and measurable from GameTrainerSharp, then qualify the existing PPO pipeline for a first bounded live training experiment.

**Architecture:** Implement the existing OpenSpec live-window design: a platform-neutral `GameTrainer.Live` environment with a Windows backend, plus a LibreMines-specific reader and profile in Games. Keep the existing environment, catalog, and dashboard contracts. Prove real input and fresh observations with negative controls before permitting a learning experiment.

**Tech Stack:** C#, .NET 10, xUnit, Win32 P/Invoke, existing TorchSharp and Avalonia; StbImageSharp for test fixtures only.

**Spec:** `openspec\changes\live-window-environment\design.md` and its three `specs\*\spec.md` files. Also read `tasks.md`, `docs\design-plan.md`, and the existing Core contracts. The training follow-up below is proposed additional scope, not covered by the current OpenSpec change.

## Global Constraints

- Target `net10.0`; Linux CI must compile and run without a game window.
- Windows backend only; an unsupported platform must fail with its platform name.
- LibreMines v2.3.0, Easy 8x8 with 10 mines; visible, unoccluded window on an unlocked interactive desktop.
- Actions in exact order: up W, down S, left A, right D, reveal O, flag P.
- Reset: Ctrl+R, settle, one cursor-activation key; initial cursor (0,0), all 64 cells hidden.
- Default action settle 0.25 s, reset settle 0.5 s, read timeout 1.5 s, retry interval approximately 50 ms.
- Episode cap 200 actions. Mine reward -10; win reward +10; otherwise +1 per newly revealed safe cell. Winning reward replaces, rather than adds to, reveal reward.
- Vector shape 832: 64 x 12 cell-state one-hots plus 64 cursor positions, exactly 65 ones. Visual RGB CHW 3x96x96, values 0..1.
- Preserve twelve states: numbers 0-8, hidden, flagged, mine. Port the measured Python classifier, not guessed thresholds.
- No runtime image packages, mouse input, simulator, VM setup, new dashboard controls, or Minecraft support.
- Metadata registration never opens a window or initializes a native backend.
- Do not send desktop input during automated tests or without an explicitly arranged live session.
- Use unique run versions. Never overwrite a real model to produce a random baseline.
- Keep `StepOutcome.Terminated` as episode completion, not an assertion of victory.
- Additional interfaces below are proposed implementation decisions within the existing design; reconcile them before dispatch, not independently in separate workers.

## Review Focus

1. Focus failure or partial `SendInput`: stop with an explicit error; never claim an action succeeded or leave a modifier intentionally held. Task 5 owns failure-path tests.
2. GDI row padding, channel order, resize, and invalid crop: produce correct RGB pixels or a clear error, not a plausible but corrupted observation. Tasks 1 and 3 own these tests.
3. Animation timeout or failed reset after a valid episode: invalidate observations instead of exposing stale state as a new episode. Task 2 owns these tests.
4. A mine ends an episode but is not a win: metrics and evaluation must not label every termination a success. Tasks 4 and 8 own these tests; training has a separate gate.
5. Reusing a baseline version containing weights: reject before any input or artifact append, preserving the old run. Task 8 owns this test.

---

## Baseline and Scope

At planning time, only `gridworld` and `gridworld-random` are registered. `GameTrainer.Live` does not exist. The solution's 23 existing tests passed during the readiness investigation.

Existing usable pieces:

- `IGameEnvironment`: `Spec`, `Reset()`, `Step(int)`, vector and visual accessors.
- `StepOutcome(float Reward, bool Terminated, bool Truncated, int Steps)`.
- `EnvironmentSpec(int VectorObservationSize, int VisualChannels, int VisualHeight, int VisualWidth, int ActionCount, IReadOnlyList<string> ActionNames)`.
- `CatalogStore`: registration, run paths, metrics, logs, and model-version metadata.
- `GenerationalPpoTrainer`: PPO, coaching, head copying, and final evaluation.

Important gap: the trainer currently counts every `Terminated` outcome as a reached goal, both during training and evaluation. That works for GridWorld, but misreports a LibreMines mine loss as a win. Do not run an experiment and publish that number as win rate.

The existing OpenSpec change explicitly excludes training performance. Tasks 1-9 implement and accept that change. The separately approved follow-up qualifies learning; it must not quietly turn this change into a larger redesign.

## Ownership and Review

The coordinating assistant acts as senior engineer: owns interfaces, dispatches bounded implementation tasks, reviews diffs and failure behavior, runs integration checks, and decides whether a gate passed.

An implementation subagent receives the design, this plan, its exact task, allowed files, dependencies, and stop condition. It writes failing tests first, implements the task, reports the red/green evidence and remaining uncertainties, then stops. It must not implement later tasks, run live keyboard checks, or silently adjust the architecture.

Review each task before dispatching dependents. Do not commit an unreviewed patch. Commit commands below are performed by the coordinator after acceptance, with the required Copilot co-author trailer.

**Updated 2026-11-25:** The user owns commits from Task 3 onward. The coordinator and subagents leave reviewed changes uncommitted; later commit steps describe the user's handoff, not authorization for an agent to commit.

Parallelize only independent tasks after their shared contracts are accepted. One live verification process at a time. No two workers write the same project, registry, or Runner file concurrently.

## File Map and Dependency Graph

| Area | Files and responsibility |
|---|---|
| Live contracts | `src\GameTrainer.Live\Frame.cs`, `PixelRect.cs`, `GameWindow.cs`, `Key.cs`, `KeyStep.cs`, `LiveGameProfile.cs`, `IGameReader.cs`, `LiveGameState.cs`, `LiveProbe.cs`, `LiveBackend.cs` |
| Platform seams | `IWindowLocator.cs`, `IScreenCapture.cs`, `IInputSender.cs`, `ILiveTiming.cs`, `NullInputSender.cs`, `FrozenCapture.cs` in the same project |
| Engine | `LiveWindowEnvironment.cs` manages reset/step/cache; `VisualObservationBuilder.cs` handles pixel projection |
| Windows | `Windows\NativeMethods.cs`, `WindowsWindowLocator.cs`, `WindowsScreenCapture.cs`, `WindowsInputSender.cs`, `WindowsDpiAwareness.cs` |
| LibreMines | `src\GameTrainer.Games\LibreMines\CellState.cs`, `LibreMinesState.cs`, `LibreMinesBoardReader.cs`, `LibreMinesReader.cs`, `LibreMinesProfile.cs`, `LibreMinesDescriptor.cs` |
| CLI | `src\GameTrainer.Runner\LiveCheckCommand.cs`, `LiveRandomCommand.cs`; dispatch only in existing `Program.cs` |
| Control logic | `src\GameTrainer.Live\Verification\LiveCheckRules.cs`, `LiveCheckMeasurements.cs`, `LiveCheckRunner.cs` |
| Tests | Corresponding focused files under `tests\GameTrainer.Tests`; fixtures under `Fixtures\LibreMines`; test doubles under `LiveTestDoubles.cs` |
| Existing integration | solution, Games/Runner/Tests project references, built-in registry, README, architecture and walkthrough docs |

Dependencies:

```text
1 contracts --> 3 pixels --> 2 engine --\
            --> 4 reader --------------+--> 6 integration --> 7 checks --> 9 live acceptance
            --> 5 Windows ------------/                \--> 8 baseline --/

9 --> separately approved training qualification --> first live PPO experiment
```

After Task 1, reader and Windows implementation can run independently of engine/pixel work if their assigned files do not overlap. Tasks 7 and 8 share Runner dispatch and test references; integrate them sequentially.

## Proposed Shared Interfaces

Use namespace `GameTrainer.Live`, Windows types in `GameTrainer.Live.Windows`. Keep game state strongly typed as a LibreMines record inheriting `LiveGameState`; use checked pattern matching in the reader, not unchecked object casts.

```csharp
public sealed record Frame(byte[] Bgra, int Width, int Height, int Stride);
public readonly record struct PixelRect(int X, int Y, int Width, int Height);
public sealed record GameWindow(nint Handle, PixelRect Bounds);
public sealed record KeyStep(Key Key, Key? Modifier = null, TimeSpan? SettleAfter = null);
public abstract record LiveGameState;

public interface IWindowLocator { GameWindow Find(string titleContains); }
public interface IScreenCapture { Frame Capture(GameWindow window); }
public interface IInputSender {
    void Focus(GameWindow window);
    void Tap(Key key);
    void Chord(Key modifier, Key key);
}
public interface ILiveTiming {
    TimeSpan Elapsed { get; }
    void Delay(TimeSpan duration);
}
public interface IGameReader {
    LiveGameState Read(Frame frame, LiveGameState? previous, int? actionIndex);
    float GetReward(LiveGameState previous, LiveGameState current);
    bool IsTerminated(LiveGameState state);
    bool IsWin(LiveGameState state);
    float[] EncodeVector(LiveGameState state);
    PixelRect? GetVisualRegion(LiveGameState state);
    int[] GetProbeState(LiveGameState state);
    bool IsCleanReset(LiveGameState state);
}
public sealed record LiveProbe(
    IReadOnlyList<int> Actions, int TargetIndex, int ExpectedBefore, int ExpectedAfter);
public sealed record LiveBackend(
    IWindowLocator WindowLocator, IScreenCapture Capture, IInputSender Input);
```

`Key` initially includes W, S, A, D, O, P and Control only. Add another key only when a test/profile needs it.

`LiveGameProfile` holds `EnvironmentSpec Spec`, title, ordered action sequences, reset sequence, the three timing durations, cap, reader, and optional probe. A reader always exists for reward/termination; vector size 0 means its vector encoder is unsupported, not that reward disappears.

Its shared constructor is `LiveGameProfile(string WindowTitleContains, EnvironmentSpec Spec, IReadOnlyList<IReadOnlyList<KeyStep>> Actions, IReadOnlyList<KeyStep> Reset, TimeSpan ActionSettle, TimeSpan ResetSettle, TimeSpan ReadTimeout, int MaxSteps, IGameReader Reader, LiveProbe? Probe = null)`. Keep these property names across workers. Production timing is `LiveTiming : ILiveTiming`.

Frame construction validates dimensions, stride, buffer length, and arithmetic overflow, and copies the source buffer. Its exposed owned `Bgra` array is treated as read-only by consumers; reusing the capture source buffer cannot mutate the accepted frame. Explicit constructors may replace positional-record shorthand while preserving names/types.

`Read(..., previous: null, actionIndex: null)` establishes reset cursor state. For a step, derive the next cursor from the last accepted state and action; retry reads use the same previous state/action, so movement is not applied twice.

`GetProbeState` returns board cell-state codes only for LibreMines, excluding inferred cursor coordinates. Otherwise the null-input control could falsely observe a change caused only by internal cursor tracking.

`UnreadableFrameException` is the retryable reader error; `BoardNotFoundException` is a separate non-retryable error. Both preserve useful diagnostics.

## Task 1: Accept Live Contracts and Test Doubles

**Status:** Completed and reviewed on 2026-11-25, commit `4394209`. Visual-only profile acceptance was corrected during review. No live desktop operations occurred.

**Files:** Create the Live project and contract/seam files above, `NullInputSender.cs`, `FrozenCapture.cs`, `ILiveTiming.cs`; modify the solution and Games/Runner/Tests references; create `LiveContractsTests.cs` and `LiveTestDoubles.cs`.

**Consumes:** Existing Core records, unchanged.

**Produces:** Shared interfaces above; `LiveGameProfile`; `NullInputSender : IInputSender`; `FrozenCapture(Frame frame) : IScreenCapture`; exceptions; a monotonic production timing implementation and a deterministic test timing implementation.

- [x] **Step 1: Write failing contract-behavior tests.** `Frozen_capture_returns_stored_frame` checks reference identity across two calls; `Frame_validation_rejects_invalid_buffer_and_stride` covers non-positive size, stride below width*4, and buffer below stride*height. Use checked arithmetic; frame ownership must not allow source-buffer reuse to mutate a cached capture. Validate the profile's action-count agreement, timing bounds, and cap. NullInputSender is parameterless and dependency-free; inspect its inert implementation here and prove disconnected input behavior with engine recording doubles in Task 2, rather than adding a downstream dependency just for a test.
- [x] **Step 2: Establish red.** Run `dotnet test --filter FullyQualifiedName~LiveContractsTests --verbosity quiet`; expected failure from missing Live types before implementation.
- [x] **Step 3: Implement contracts and doubles.** Create `GameTrainer.Live.csproj` referencing Core, target net10.0. Add it with `dotnet sln GameTrainerSharp.slnx add .\src\GameTrainer.Live\GameTrainer.Live.csproj`; add needed project references with `dotnet reference add --project <project> <reference>` or the installed SDK's documented equivalent. Do not add unused image or native dependencies.
- [x] **Step 4: Establish green.** Run the targeted tests and `dotnet build GameTrainerSharp.slnx --no-restore --verbosity quiet`. Verify no platform-dependent calls occur in contract construction.
- [x] **Step 5: Coordinator review and commit.** Stage only task files; commit `feat: add live environment contracts and test doubles`.

**Stop:** No environment loop, Windows interop, or LibreMines implementation.

## Task 2: Implement the Reset/Step State Machine

**Status:** Implemented and reviewed on 2026-11-25; left uncommitted for the user. Uses the earlier, still-uncommitted Task 3 pixel builder. All execution used fake capture/input, not a real game window.

**Files:** Create `LiveWindowEnvironment.cs`, `LiveWindowEnvironmentTests.cs`; extend shared test doubles as needed without changing accepted interfaces.

**Consumes:** Task 1 contracts.

**Produces:** `LiveWindowEnvironment(LiveGameProfile profile, LiveBackend backend, ILiveTiming timing) : IGameEnvironment`; read-only `LiveGameState CurrentState`, `Frame CurrentFrame`, and `bool IsWin`.

- [x] **Step 1: Write failing engine tests.** `Reset_sends_sequence_and_caches_initial_frame` asserts reset keys/order/delays and steps 0. `Step_delivers_action_and_returns_reader_reward` asserts W, reward 7, steps 1. `Both_observations_share_one_accepted_frame` checks repeated reads do not capture again. Add missing-title, focus failure, actions -1/6 for a six-action profile, cap truncation, terminal-at-cap taking precedence, and step-after-done errors.
- [x] **Step 2: Write failing retry/failure tests.** One unreadable capture followed by a readable capture succeeds; perpetual unreadability rethrows with cell coordinates after the fake deadline; board-not-found is not retried; retrying does not advance cursor twice; failed reset/step invalidates observations and further step calls until successful reset.
- [x] **Step 3: Establish red.** Run `dotnet test --filter FullyQualifiedName~LiveWindowEnvironmentTests --verbosity quiet`.
- [x] **Step 4: Implement the engine.** Locate lazily at reset, focus before any reset/action input, execute configured intermediate delays, settle then retry using monotonic timing, and publish state/frame only after a successful read. Missing/invalid setup sends no keys. Vector size 0 throws a descriptive unsupported-vector error. Use the accepted Task 3 visual builder without introducing temporary projection code.
- [ ] **Step 5: User commit after green and coordinator review.** Focused contract/engine/pixel tests and the full solution passed; review complete. Suggested message `feat: implement live reset and step state machine`. Commit the prerequisite picture-preparation slice first, or include it with this change.

**Stop:** No OS access and no classifier. If Task 3 is not yet available, finish this task together with Task 3 before committing rather than introducing a temporary production abstraction.

## Task 3: Project Captured Pixels into Visual Observations

**Status:** Implemented and reviewed on 2026-11-25; left uncommitted for the user. Engine accessor integration/caching belongs to Task 2, which has not started.

**Files:** Create `VisualObservationBuilder.cs`, `VisualObservationBuilderTests.cs`; connect the environment visual accessor.

**Consumes:** `Frame`, optional `PixelRect`, `EnvironmentSpec`.

**Produces:** `VisualObservationBuilder.Build(Frame frame, PixelRect? region, EnvironmentSpec spec) -> VisualFrame`.

- [x] **Step 1: Write failing pixel tests.** A padded BGRA source containing red/green/blue verifies RGB CHW and normalization; a 2x2 source downscaled to 1x1 checks exact area averages. Different source sizes give the same 3x84x84 shape. Non-square crop picks the correct region. Out-of-frame/zero-size crop and unsupported channel count fail explicitly.
- [x] **Step 2: Establish red.** Run `dotnet test --filter FullyQualifiedName~VisualObservationBuilderTests --verbosity quiet`.
- [x] **Step 3: Implement plain-C# area-average resize.** Honor stride and pixel offsets; use fractional source-area overlap rather than nearest-neighbor sampling. Return exactly channels*height*width floats, no runtime bitmap library. Cache the result per accepted engine tick when Task 2 implements the engine.
- [x] **Step 4: Establish green.** Standalone pixel tests and the full solution passed. Run pixel and engine tests together when Task 2 adds the engine, including unsupported vector access and single-frame caching.
- [ ] **Step 5: User commit after coordinator review.** Review complete; suggested message `feat: add normalized live visual observations`.

## Task 4: Read and Score LibreMines Boards

**Files:** Create the LibreMines state/reader files, `LibreMinesBoardReaderTests.cs`, `LibreMinesReaderTests.cs`, and fixture directory; modify only Tests package/content entries.

**Consumes:** Live reader/frame contracts.

**Produces:** `CellState` codes 0-8, Hidden=9, Flagged=10, Mine=11; `LibreMinesState` stores 64 row-major cells, cursor row/column, and located board bounds; `LibreMinesBoardReader.Read(Frame frame) -> (CellState[] Cells, PixelRect Bounds)`; `LibreMinesReader : IGameReader` with profile-supplied reward values.

- [ ] **Step 1: Resolve fixture prerequisite.** Verify access to the sibling Python M5 source and all nine PNGs specified in OpenSpec. Copy the expected 8x8 grid and measured palettes/thresholds exactly, recording source provenance. The sibling source was not inspected during this planning task. If absent, request those inputs; do not invent fixtures or classifier constants. No network sharing of local code.
- [ ] **Step 2: Write failing fixture tests.** Reference full board matches all 64 expected states; each supplied single-cell fixture matches its recorded state; cursor-hidden stays Hidden and cursor-flagged stays Flagged. Unknown cell gives row/column. Translated/nearest-neighbor-scaled board yields the same grid; chooser/no-board gives an Easy-game suggestion. Synthetic known-palette cases cover states not individually represented by PNGs.
- [ ] **Step 3: Write failing scoring/state tests.** Seven new safe cells => 7/nonterminal; mine => -10/terminal/not-win; 54 safe cells => 10/terminal/win. Moves, flags, and unchanged reveals => 0. Cursor clamps at both edges; vector length 832, values only 0/1, sum 65, exact cell/cursor slots. Probe projection excludes cursor changes.
- [ ] **Step 4: Establish red.** Run `dotnet test --filter "FullyQualifiedName~LibreMinesBoardReaderTests|FullyQualifiedName~LibreMinesReaderTests" --verbosity quiet`.
- [ ] **Step 5: Implement the port.** Add StbImageSharp to Tests only using the package manager. Copy fixtures with copy-to-output metadata. Implement largest solid dark square detection with the specified connected-component method and measured classification. Do not swallow unknown appearance errors. Cursor update uses the previous accepted state and action, not a mutable counter advanced on every retry.
- [ ] **Step 6: Establish green and commit.** Run both test classes. Review priority mine before win before reveal delta; commit `feat: read and score LibreMines Easy boards`.

## Task 5: Implement Windows Capture and Input

**Files:** Create Windows backend files, `LiveBackendFactory.cs`, `WindowsBackendTests.cs`.

**Consumes:** Platform-neutral seams.

**Produces:** `LiveBackendFactory.Create() -> LiveBackend`; Windows implementations of the three seams; `WindowsDpiAwareness.Initialize()` called once before window discovery.

- [ ] **Step 1: Write failing boundary tests.** Assert x64 native INPUT size 40; virtual-key mapping for W/S/A/D/O/P/Control; non-Windows backend selection throws a platform-naming error. Put native calls behind a small internal test seam only where required to simulate failures.
- [ ] **Step 2: Write failing native failure tests.** Simulated foreground acquisition failure sends zero inputs. A partial/zero SendInput result throws with the native error. A failed capture still releases created DC/bitmap resources. Chord failure attempts necessary key release and surfaces cleanup failure as well as the primary error. Do not broadly catch and report success.
- [ ] **Step 3: Establish red.** Run `dotnet test --filter FullyQualifiedName~WindowsBackendTests --verbosity quiet`. These tests must not invoke the real desktop.
- [ ] **Step 4: Implement native adapters.** Enumerate the Default desktop, match title, get extended frame bounds, initialize per-monitor-v2 DPI awareness, and capture via GDI BitBlt into owned BGRA bytes. Acquire and verify foreground using the specified thread-input technique; check native return values. Release native resources in finally/SafeHandle paths and mark Windows entry points with SupportedOSPlatform.
- [ ] **Step 5: Establish green and commit.** Run targeted tests and Release solution build. Linux CI is the final cross-platform compilation gate; do not claim Windows-only testing proves Linux compatibility. Commit `feat: add Windows live window backend`.

**Stop:** No live capture or keys yet; those require Task 9's arranged session.

## Task 6: Register LibreMines and Prove End-to-End Fake Play

**Files:** Create `LibreMinesProfile.cs`, `LibreMinesDescriptor.cs`, `LibreMinesEnvironmentTests.cs`; modify `GridWorldDescriptors.cs` registry.

**Consumes:** Tasks 2-5.

**Produces:** `LibreMinesProfile.Create() -> LiveGameProfile`; `LibreMinesDescriptor : IGameDescriptor`, id `libremines-easy`, lazy environment creation through the runtime backend.

- [ ] **Step 1: Write failing registration tests.** BuiltInGames includes id/spec/name while the backend/window is unavailable; registration in a temp CatalogStore succeeds. Spec is 832 / 3x96x96 / six ordered actions.
- [ ] **Step 2: Write failing integration test.** Replay fixture frames through fake capture: reset, down/right/right/flag, exactly cell (1,2) changes Hidden->Flagged, reward 0, correct cursor, fresh same-tick vector/visual. Probe is [1,3,3,5], target row-major index 10. Cover reset after mine and 200-step truncation.
- [ ] **Step 3: Establish red.** Run `dotnet test --filter FullyQualifiedName~LibreMinesEnvironmentTests --verbosity quiet`.
- [ ] **Step 4: Implement profile/descriptor.** Ctrl+R has a 0.5 s intermediate settle before W activation; apply the profile's final reset settle before reading. Preserve the existing 0.25 s action settle and 1.5 s read timeout. Metadata construction must never call backend creation.
- [ ] **Step 5: Establish green and commit.** Run integrated engine/reader/pixel tests together and existing catalog tests. Commit `feat: register the live LibreMines Easy environment`.

## Task 7: Add Evidence-Based Live Checks

**Files:** Create Verification files, `LiveCheckCommand.cs`, `LiveCheckRulesTests.cs`, `LiveCheckCommandTests.cs`; modify Runner dispatch and add its project reference to Tests.

**Consumes:** Profiles, reader board projection, backend factory, null input and frozen capture.

**Produces:** `LiveCheckRules.KeysLive(int[] before, int[] after, LiveProbe probe) -> bool`; `NullInput(int[] before, int[] after) -> bool`; `FrozenFrame(int[] before, int[] frozenAfter, int[] liveAfter, LiveProbe probe) -> bool`; `UnattendedReset(IReadOnlyList<bool> clean) -> bool`; `LiveCheckCommand.Run(string gameId, TextWriter output) -> int`.

- [ ] **Step 1: Write failing pure-control tests.** Target hidden->flagged only => keys PASS; wrong target/extra change => FAIL. Null state identical => PASS, any change => FAIL. Frozen unchanged plus fresh exact probe => PASS; either stale fresh capture or changed frozen state => FAIL. Twenty clean resets => PASS; 19/20, fewer than 20, or one dirty => FAIL.
- [ ] **Step 2: Write failing command tests.** Fake-backed all-pass => four evidence lines, overall PASS, exit 0. Failed executed control => FAIL/exit 1. Missing window/backend/reader capability/probe => NOT RUN with reason/exit 2, never PASS. Inject the backend factory/output for tests; do not test native input.
- [ ] **Step 3: Establish red.** Run the two LiveCheck test classes with one filter.
- [ ] **Step 4: Implement collection and dispatch.** Recognize `live-check` before training option parsing. Each control starts from a deliberately reset live board. For null input, establish a real clean baseline first, then disconnect input; do not pretend null reset performed Ctrl+R. Frozen/live comparisons use independent reads of the stored frame and fresh capture, not inferred cursor changes. Print measurements that justify each result.
- [ ] **Step 5: Establish green and commit.** Run command and rules tests plus existing Runner-related coverage; commit `feat: add controlled live environment verification`.

## Task 8: Record a Real Random-Agent Baseline

**Files:** Create `LiveRandomCommand.cs`, `LiveRandomCommandTests.cs`; modify Runner dispatch/preflight and focused parent/vector tests.

**Consumes:** Live environment `IsWin`, CatalogStore, profile spec.

**Produces:** `LiveRandomCommand.Run(string gameId, int episodes, string version, ICatalogStore store, TextWriter output, Random rng) -> int`, with injected environment creation for tests.

- [ ] **Step 1: Write failing baseline tests.** Ten fake episodes create ten metrics/log entries and final metadata, with no model.pt; a mine metric is win 0 and an actual win is 1. Aggregate score uses completed episodes. Mid-run failure preserves completed metrics/log and prints error/nonzero exit. Zero/negative episodes reject before environment creation.
- [ ] **Step 2: Write failing preflight tests.** Existing version/weights rejects before keys or file append. Naming the baseline as training parent throws weights-file-not-found before training. Vector-size-0 selection rejects before allocating the policy or opening the window. Existing GridWorld invocations and baseline dispatch remain usable.
- [ ] **Step 3: Establish red.** Run focused LiveRandom and preflight tests together.
- [ ] **Step 4: Implement baseline/preflight.** Dispatch `live-random --game <id> --episodes <n> [--version] [--catalog]`; default version random-baseline. Uniform action selection uses rng.Next(ActionCount). Keep existing catalog schema, standard paths, Scratch/Vector baseline metadata per design, and no weights. On failure preserve completed episode evidence; never label a partial run as successful.
- [ ] **Step 5: Establish green and commit.** Run baseline/preflight/catalog tests together; commit `feat: persist live LibreMines random baselines`.

## Task 9: Accept Live Operation and Document It

**Files:** Modify `README.md`, `docs\design-plan.md`, `docs\walkthrough.md`, `docs\TURNOVER.md`, and the existing OpenSpec task checkboxes after verification.

**Consumes:** Accepted Tasks 1-8 and an explicitly arranged Windows/LibreMines session.

**Produces:** Reproducible commands, recorded real-world evidence, a catalog baseline visible in the dashboard.

- [ ] **Step 1: Run final automated integration.** `dotnet test GameTrainerSharp.slnx --configuration Release --verbosity quiet`; require all tests passing and Linux CI green. Existing format/lint checks, if introduced or configured by the repository, must pass too.
- [ ] **Step 2: Arrange the live session.** Confirm v2.3.0 Easy, visible window, unlocked desktop, no concurrent input worker, and permission to focus/type into LibreMines. Verify fixture source inputs and current palette before diagnosing learning.
- [ ] **Step 3: Run live verification.** `dotnet run --project .\src\GameTrainer.Runner -- live-check --game libremines-easy`; require all four controls PASS, exit 0. Record date, Windows version, window size, exact evidence, and wall-clock. Failure blocks the next step.
- [ ] **Step 4: Verify cursor edges physically.** Observe up/left at (0,0) and down/right at (7,7). If LibreMines wraps rather than clamps, stop and revise spec/reader/tests; do not fake the expected outcome.
- [ ] **Step 5: Run baseline and inspect dashboard.** `dotnet run --project .\src\GameTrainer.Runner -- live-random --game libremines-easy --episodes 10 --version random-baseline-<unique-suffix>`; launch the existing GUI and verify ten episodes, correct reward/win rate, curve/log, and no weights file. Record actual outcomes, not promised ones.
- [ ] **Step 6: Document and commit.** Publish the real commands, desktop limitations, failure behavior, and acceptance evidence. Mark only completed OpenSpec tasks. Commit `docs: record verified LibreMines live operation`.

**Milestone:** LibreMines works as an environment, including unattended random play. This is not evidence that a learned policy wins.

## Separately Gated Follow-Up: First Live Learning Run

Do not dispatch these implementation tasks until Task 9 passes and the user approves the training design. Create a separate OpenSpec change and commit-sized plan; keep the six-action profile fixed for the first experiment.

### Training slice A: Correct Success Semantics

Proposed approach: add `IEpisodeSuccessProvider` in Core with `bool IsSuccessfulEpisode { get; }`. LiveWindowEnvironment implements it via reader.IsWin. The trainer uses it when supplied, with the existing termination behavior retained for environments that lack it.

Tests must prove mine loss=>0, win=>1, truncation=>0 in both training batch metrics and final evaluation, while existing GridWorld behavior is unchanged. Review this optional shared contract against the architecture before coding; do not introduce a Brain dependency on Live or special-case a game id.

### Training slice B: Qualify PPO with the Actual LibreMines Contract

Use fake-backed LibreMines frames/actions to run a short Vector Scratch PPO test with 832 inputs and six actions, finite metrics/weights, weight reload, and truthful success counts. Confirm no extra screen capture occurs when a policy asks for observations.

Assess late-run failure and Ctrl+C behavior before unattended learning: existing training saves weights only at completion and metrics only at batch boundaries. Decide whether the first run is explicitly disposable or needs checkpoint/cancellation changes. Do not promise resumable training when it does not exist.

### Training slice C: Run a Bounded Vector Smoke Experiment

Proposed first run: 20 training episodes, Vector/Scratch, unique version, existing trainer configuration. This is an operational smoke test, not a win-rate gate. The trainer currently adds 50 evaluation episodes even to a short training run; include them in the approved desktop time budget.

```powershell
dotnet run --project .\src\GameTrainer.Runner -- --game libremines-easy --version libremines-vector-smoke-<unique-suffix> --modality Vector --mode Scratch --episodes 20
```

At 200 steps and 0.25 s minimum settle, 70 capped episodes consume approximately 58 minutes in action delays alone, plus reset, capture, reading and optimization. Earlier terminations shorten it. Measure actual throughput before agreeing to a larger experiment; "small episode count" does not mean a quick live run.

Acceptance: run completes, metrics are finite, mine losses are not wins, saved weights reload, catalog/dashboard are readable, and no wrong-window input occurs. Failures block scaling.

### Training slice D: Evaluate Learning, Not Just Completion

Once throughput is measured, approve a larger episode/time budget and compare a saved vector policy with random play on fresh Easy boards. Report episodes, wins, losses, truncations, mean reward, safe-cell progress, and steps/time; reward alone can reward safe reveals without completing boards.

Live boards are not presently seedable through this profile. Do not claim same-seed reproducibility or meaningful improvement from one tiny run. Agree on the evaluation sample and success threshold before presenting a model as trained.

Only after a useful vector parent exists, propose the visual student experiment. The current visual crop may not expose cursor position on revealed cells; capture representative frames and settle this observability issue before expecting the visual student to match the vector teacher. Direct-cell macros, reward shaping, recurrent policies, faster capture, and simulators remain later choices requiring explicit design changes.

## First Subagent Assignment

**Completed code slice: Task 1, contracts plus inert test doubles.**

Give one implementation subagent this plan, the existing OpenSpec design/specs, Core contracts, and permission to modify only Task 1 files/references. Request failing tests, minimal implementation, targeted green results, and a concise changed-files report. Stop before Task 2.

Coordinator acceptance: no OS side effects, correct shared signatures, meaningful contract validation, solution builds, and existing tests remain passing. Only then commit and dispatch dependent work.

**Next code slice:** Windows capture/input backend (Task 5) or LibreMines board reader (Task 4, once its reference fixtures are available). The reset/step engine is reviewed; no backend, classifier or further implementation is authorized by this slice approval.

## Completion and Self-Review

- [x] Existing spec coverage mapped: contracts/metadata (1,6), reset/actions/retry/cap (2), visual/vector behavior (3,4), Windows (5), controls (7), baseline/artifacts/preflight (8), live acceptance/docs (9).
- [x] Five review risks each assigned to concrete tests.
- [x] Shared interfaces defined once; later tasks consume them.
- [x] Fixtures and physical desktop access surfaced as prerequisites, not assumed available.
- [x] Training outside existing scope explicitly gated; loss/win metric bug identified before learning.
- [x] Each implementation unit has a red/green/review/commit gate; OS execution isolated from automated tests.
- [x] User approved the plan and the first subagent code slice on 2026-11-25.
