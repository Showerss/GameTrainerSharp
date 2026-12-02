# GameTrainerSharp v1.1 — Game Boy Emulator Backend & Snake Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a reusable headless Game Boy emulator host (`GameTrainer.GameBoy`) over the MIT-licensed SameBoy libretro core and prove it end-to-end with pixel-only Visual PPO training, offline playback, and 3Blue1Brown-style architecture diagrams on Game Boy Snake.

**Architecture:** `GameTrainer.GameBoy` defines a clean `IGameBoyCore` seam backed by a thin C# P/Invoke wrapper around `sameboy_libretro` (`LibretroGameBoyCore`), a pure functional `FramePreprocessor` (160x144 RGB24 -> 4x36x40 stacked grayscale `VisualFrame`), and a reusable `GameBoyEnvironment` (`IGameEnvironment`) driven by data-only `GameBoyGameProfile` definitions. Small backward-compatible extensions in `Core` (`StepOutcome.ReachedGoal`, Game Boy `ErrorCodes`) and `Brain` (opt-in GAE, minibatching, gradient clipping) let Snake train cleanly on CPU without changing any v1.0 GridWorld behavior.

**Tech Stack:** .NET 10 / C#, xUnit, TorchSharp-cpu, Avalonia UI, P/Invoke (`NativeLibrary`), MIT-licensed `sameboy_libretro` (Windows x64 / Linux x64), MIT-licensed homebrew Game Boy Snake ROM (`roms/gb-snake/`), PowerShell (`scripts/setup-gameboy.ps1`).

**Spec:** `docs/superpowers/specs/2026-12-02-v1-1-gameboy-snake-design.md`

## Global Constraints

- Target `.NET 10` (`net10.0`), functional core / imperative shell style, XML doc comments (`/// <summary>`) on every public type and member.
- Zero breaking changes to v1.0 GridWorld (`v1` command, `CatalogStore` format, and all 232 existing tests must continue to pass).
- MIT-compatible licensing only: use `SameBoy` (MIT, built-in open-source boot ROMs), never GPL cores (e.g., Gambatte) or copyrighted Nintendo BIOS/ROMs.
- All unit tests run fast (<5s) against an in-memory `FakeGameBoyCore` so `dotnet test` succeeds on Windows and Ubuntu CI without requiring a downloaded native core.
- All operational failures (missing/corrupt core, missing/invalid ROM, save-state failure, invalid RAM read, concurrent libretro instance) must throw via `ErrorDiagnostic` with stable `ErrorCodes`.
- Pixel-only v1.1 scope: `gb-snake` trains in `Visual` modality (`4x36x40` stacked frames) using minimal WRAM reads for score and game-over; RAM-based Vector coaching is deferred to v1.2.
- Qualification bar: 5-seed Visual/Scratch run on `gb-snake` reaches aggregate mean apples >= `3.0` and strictly `> 3x` uniform-random baseline within a ~5–15 minute CPU budget.
- Every version includes a dedicated 3Blue1Brown-styled UML class diagram + sequence diagram highlighting New / Updated / Unchanged components.

## Review Focus

1. **Corrupt or missing native core / ROM path:** Passing a nonexistent or non-library file to `LibretroGameBoyCore` or `GameBoyEnvironment` must fail cleanly with `ErrorCodes.GbCoreLoadFailed` / `ErrorCodes.GbRomInvalid` and context metadata—never an unhandled `DllNotFoundException` or `AccessViolationException`. (Pinned in Task 4 & Task 5 tests.)
2. **Concurrent `LibretroGameBoyCore` instances in one process:** Because libretro cores store global C state per loaded binary, opening a second `LibretroGameBoyCore` while one is live must fail fast with `ErrorCodes.GbConcurrentInstance` instead of silently corrupting memory. (Pinned in Task 4 tests.)
3. **Snake death counted as 100% GoalRate:** Calling `GenerationalPpoTrainer.Train` or `Evaluate` on an environment where `Terminated = true` and `ReachedGoal = false` must record `GoalRate = 0f`, while GridWorld (`ReachedGoal = null`) continues to treat `Terminated = true` as a goal. (Pinned in Task 1 tests.)
4. **WRAM out-of-bounds read or empty save-state buffer:** A profile reading past `ReadWram().Length` or a core returning an empty state buffer must raise `ErrorCodes.GbMemoryReadFailed` / `ErrorCodes.GbSaveStateFailed` instead of `IndexOutOfRangeException`. (Pinned in Task 3 & Task 4 tests.)
5. **Starvation / infinite-loop episode in Snake:** If the agent loops forever without eating or dying, `GameBoyEnvironment` must truncate at `StarvationLimit` or `MaxSteps` with `Truncated = true, Terminated = false, ReachedGoal = false` so training never hangs. (Pinned in Task 3 & Task 5 tests.)

---

### Task 1: Non-Breaking Core & Trainer Extensions

**Files:**
- Modify: `src/GameTrainer.Core/StepOutcome.cs:1-16`
- Modify: `src/GameTrainer.Core/Diagnostics/ErrorCodes.cs:1-36`
- Modify: `src/GameTrainer.Brain/GenerationalPpoTrainer.cs:10-260` (and `UpdatePolicy` method)
- Test: `tests/GameTrainer.Tests/CoreAndTrainerV11Tests.cs`

**Interfaces:**
- Produces:
  - `StepOutcome(float Reward, bool Terminated, bool Truncated, int Steps, bool? ReachedGoal = null)` with `bool IsGoal => ReachedGoal ?? Terminated;`
  - `ErrorCodes`: `GbCoreLoadFailed = "GB_CORE_LOAD_FAILED"`, `GbRomInvalid = "GB_ROM_INVALID"`, `GbSaveStateFailed = "GB_SAVE_STATE_FAILED"`, `GbMemoryReadFailed = "GB_MEMORY_READ_FAILED"`, `GbConcurrentInstance = "GB_CONCURRENT_INSTANCE"`
  - `TrainingConfig`: optional parameters `float GaeLambda = 1.0f`, `int MinibatchSize = 0` (`0` = full batch, preserving v1.0 behavior), `float MaxGradNorm = 0f` (`0` = disabled, preserving v1.0 behavior)

- [ ] **Step 1: Write failing tests in `tests/GameTrainer.Tests/CoreAndTrainerV11Tests.cs`**

```csharp
[Fact]
public void StepOutcome_DefaultsIsGoalToTerminated_AndAllowsExplicitOverride()
{
    var gridWin = new StepOutcome(1f, Terminated: true, Truncated: false, Steps: 4);
    var snakeDeath = new StepOutcome(-1f, Terminated: true, Truncated: false, Steps: 12, ReachedGoal: false);
    var snakeGoal = new StepOutcome(1f, Terminated: false, Truncated: true, Steps: 50, ReachedGoal: true);

    Assert.True(gridWin.IsGoal);
    Assert.False(snakeDeath.IsGoal);
    Assert.True(snakeGoal.IsGoal);
}

[Fact]
public void Trainer_DoesNotCountDeathTerminationAsGoal_WhenReachedGoalIsFalse()
{
    // Stub IGameEnvironment that terminates on step 1 with Reward = -1f, ReachedGoal = false
    // Train for 4 episodes with BatchEpisodes = 2 -> assert FinalGoalRate == 0f and all metrics GoalRate == 0f
}

[Fact]
public void Trainer_SupportsGaeMinibatchAndGradClipping_WithFiniteMetrics()
{
    // Train GridWorldFixedDescriptor for 20 episodes with GaeLambda = 0.95f, MinibatchSize = 32, MaxGradNorm = 0.5f
    // Assert finite FinalMeanReward and non-empty Metrics
}
```

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test --filter CoreAndTrainerV11Tests`
Expected: FAIL (compile error: `ReachedGoal` / `IsGoal` / `GaeLambda` not defined).

- [ ] **Step 3: Implement `StepOutcome.ReachedGoal`, Game Boy `ErrorCodes`, and opt-in PPO upgrades**

- In `src/GameTrainer.Core/StepOutcome.cs`: add `bool? ReachedGoal = null` as the last positional parameter (keeping 4-arg callers source-compatible) and `public bool IsGoal => ReachedGoal ?? Terminated;`.
- In `src/GameTrainer.Core/Diagnostics/ErrorCodes.cs`: add the 5 `Gb*` constants listed in Interfaces.
- In `src/GameTrainer.Brain/GenerationalPpoTrainer.cs`:
  - Replace `if (outcome.Terminated)` goal counting in `Train` and `Evaluate` with `if (outcome.IsGoal)`.
  - Extend `TrainingConfig` with `float GaeLambda = 1.0f`, `int MinibatchSize = 0`, `float MaxGradNorm = 0f` (validate `GaeLambda in (0, 1]`, `MinibatchSize >= 0`, `MaxGradNorm >= 0`).
  - In `UpdatePolicy`: compute GAE advantages when `GaeLambda < 1.0f` (with bootstrap value `nextValue` on truncated non-terminal steps); shuffle and iterate minibatches when `MinibatchSize > 0`; call `torch.nn.utils.clip_grad_norm_(student.parameters(), config.MaxGradNorm)` when `MaxGradNorm > 0`.

- [ ] **Step 4: Run full test suite to verify pass and zero regressions**

Run: `dotnet test --verbosity minimal`
Expected: PASS (all 232 existing tests + new `CoreAndTrainerV11Tests`).

- [ ] **Step 5: Commit**

```powershell
git add src/GameTrainer.Core/StepOutcome.cs src/GameTrainer.Core/Diagnostics/ErrorCodes.cs src/GameTrainer.Brain/GenerationalPpoTrainer.cs tests/GameTrainer.Tests/CoreAndTrainerV11Tests.cs
git commit -m "feat: add StepOutcome.IsGoal, GameBoy error codes, and opt-in PPO GAE/minibatching`n`nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

---

### Task 2: `GameTrainer.GameBoy` Project, `IGameBoyCore`, and Pure `FramePreprocessor`

**Files:**
- Create: `src/GameTrainer.GameBoy/GameTrainer.GameBoy.csproj`
- Modify: `GameTrainerSharp.slnx`
- Modify: `tests/GameTrainer.Tests/GameTrainer.Tests.csproj`
- Create: `src/GameTrainer.GameBoy/GameBoyButtons.cs`
- Create: `src/GameTrainer.GameBoy/IGameBoyCore.cs`
- Create: `src/GameTrainer.GameBoy/FramePreprocessor.cs`
- Create: `tests/GameTrainer.Tests/GameBoy/FakeGameBoyCore.cs`
- Test: `tests/GameTrainer.Tests/GameBoy/FramePreprocessorTests.cs`

**Interfaces:**
- Produces:
  - `[Flags] public enum GameBoyButtons { None = 0, Right = 1, Left = 2, Up = 4, Down = 8, A = 16, B = 32, Select = 64, Start = 128 }`
  - `public interface IGameBoyCore : IDisposable`:
    - `const int ScreenWidth = 160; const int ScreenHeight = 144;`
    - `void LoadRom(ReadOnlySpan<byte> romBytes);`
    - `void SetButtons(GameBoyButtons buttons);`
    - `void StepFrame();`
    - `ReadOnlySpan<byte> ReadWram();`
    - `void CopyFramebufferRgb24(Span<byte> destination);`
    - `byte[] SaveState();`
    - `void LoadState(ReadOnlySpan<byte> state);`
  - `public sealed class FramePreprocessor(int stackSize = 4, int targetWidth = 40, int targetHeight = 36)`:
    - `int StackSize`, `int TargetWidth`, `int TargetHeight`
    - `VisualFrame Reset(ReadOnlySpan<byte> rgb24Frame)` (fills all `StackSize` channels with the initial downsampled grayscale frame)
    - `VisualFrame Push(ReadOnlySpan<byte> rgb24Frame)` (shifts oldest frame out, appends newest, returns CHW `VisualFrame(StackSize, TargetHeight, TargetWidth)`)
    - `static float[] DownsampleRgb24ToGrayscale(ReadOnlySpan<byte> rgb24, int srcWidth, int srcHeight, int dstWidth, int dstHeight)` (pure 4x4 box-average luminance `[0, 1]`)

- [ ] **Step 1: Scaffold `GameTrainer.GameBoy.csproj`, wire solution & test reference, and write failing `FramePreprocessorTests.cs`**

```csharp
[Fact]
public void DownsampleRgb24ToGrayscale_AveragesBlocksIntoNormalized0To1Range()
{
    // 160x144 solid white (255,255,255) -> 40x36 all 1.0f; solid black -> all 0.0f
}

[Fact]
public void FramePreprocessor_ResetFillsStack_AndPushShiftsOldestFrameOut()
{
    // Reset with frame intensity 0.2 -> all 4 channels == 0.2
    // Push frame intensity 0.8 -> channels [0..2] == 0.2, channel [3] == 0.8
    // VisualFrame shape is (Channels: 4, Height: 36, Width: 40)
}

[Fact]
public void DownsampleRgb24ToGrayscale_RejectsWrongBufferLength()
{
    // Passing wrong byte count throws ArgumentException with ErrorCodes.ObsShapeInvalid
}
```

- [ ] **Step 2: Run test to verify failure**

Run: `dotnet test --filter FramePreprocessorTests`
Expected: FAIL (types not yet implemented).

- [ ] **Step 3: Implement `GameBoyButtons`, `IGameBoyCore`, `FramePreprocessor`, and `FakeGameBoyCore`**

- `GameTrainer.GameBoy.csproj` targets `net10.0` and references `GameTrainer.Core`.
- `FramePreprocessor.DownsampleRgb24ToGrayscale` computes Rec.601 luminance `(0.299f * r + 0.587f * g + 0.114f * b) / 255f` averaged over each `(srcWidth / dstWidth) x (srcHeight / dstHeight)` block; validates exact buffer size `srcWidth * srcHeight * 3` and clean divisibility.
- `FakeGameBoyCore` provides configurable WRAM bytes, framebuffer generator, deterministic save-state byte copy, and frame/button history for tests.

- [ ] **Step 4: Run tests to verify pass**

Run: `dotnet test --filter FramePreprocessorTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add GameTrainerSharp.slnx src/GameTrainer.GameBoy/ tests/GameTrainer.Tests/GameTrainer.Tests.csproj tests/GameTrainer.Tests/GameBoy/
git commit -m "feat: add GameTrainer.GameBoy contracts and pure FramePreprocessor`n`nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

---

### Task 3: `GameBoyGameProfile` & `GameBoyEnvironment`

**Files:**
- Create: `src/GameTrainer.GameBoy/GameBoyGameProfile.cs`
- Create: `src/GameTrainer.GameBoy/GameBoyEnvironment.cs`
- Test: `tests/GameTrainer.Tests/GameBoy/GameBoyEnvironmentTests.cs`

**Interfaces:**
- Consumes: `IGameBoyCore`, `GameBoyButtons`, `FramePreprocessor`, `IGameEnvironment`, `StepOutcome`, `ErrorCodes`
- Produces:
  - `public sealed record BootStep(GameBoyButtons Buttons, int Frames);`
  - `public sealed record GameBoyRamState(int Score, bool IsGameOver, float[]? VectorFeatures = null);`
  - `public sealed record GameBoyGameProfile(string Id, string DisplayName, string Description, IReadOnlyList<GameBoyButtons> ActionButtons, IReadOnlyList<string> ActionNames, int FrameSkip, int ActionHoldFrames, int MaxJitterFrames, int MaxSteps, int StarvationLimit, float AppleReward, float DeathPenalty, float StepPenalty, IReadOnlyList<BootStep> BootSequence, Func<ReadOnlySpan<byte>, GameBoyRamState> ReadState)`:
    - `EnvironmentSpec BuildSpec(int stackSize = 4, int visualWidth = 40, int visualHeight = 36)`
  - `public sealed class GameBoyEnvironment : IGameEnvironment, IDisposable`:
    - Constructor: `GameBoyEnvironment(IGameBoyCore core, GameBoyGameProfile profile, byte[] romBytes, Random? rng = null, int stackSize = 4)`
    - Exposes `ReadOnlySpan<byte> LastRawRgb24Frame` (for offline `playback.html` capture of crisp 160x144 frames)
    - Exposes `int LastScore` (apples eaten in current episode)

- [ ] **Step 1: Write failing tests in `tests/GameTrainer.Tests/GameBoy/GameBoyEnvironmentTests.cs`**

```csharp
[Fact]
public void Reset_CapturesStartSaveStateOnce_AndRestoresWithJitterOnSubsequentResets()
{
    // First Reset loads ROM, runs BootSequence, captures SaveState once
    // Second Reset calls LoadState (not BootSequence again) and steps 0..MaxJitterFrames
}

[Fact]
public void Step_ComputesScoreDeltaReward_DeathTermination_AndReachedGoalFalse()
{
    // Score increases 0 -> 1 => Reward == AppleReward + StepPenalty, Done == false
    // IsGameOver becomes true => Reward == DeathPenalty + StepPenalty, Terminated == true, ReachedGoal == false
}

[Fact]
public void Step_TruncatesOnStarvationLimit_AndMaxSteps()
{
    // No score increase for StarvationLimit steps => Truncated == true, Terminated == false, IsGoal == false
}

[Fact]
public void Step_ThrowsGbMemoryReadFailed_WhenWramIsTooSmall()
{
    // Fake core returns empty WRAM -> profile reader throws -> wrapped with ErrorCodes.GbMemoryReadFailed
}

[Fact]
public void Reset_ThrowsGbSaveStateFailed_WhenCoreReturnsEmptyState()
{
    // Fake core returns [] from SaveState -> throws with ErrorCodes.GbSaveStateFailed
}
```

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test --filter GameBoyEnvironmentTests`
Expected: FAIL.

- [ ] **Step 3: Implement `GameBoyGameProfile` and `GameBoyEnvironment`**

- `GameBoyEnvironment.Reset()`: on first call loads ROM, executes `BootSequence`, snapshots `_gameplayStartState = _core.SaveState()` (throwing `ErrorCodes.GbSaveStateFailed` if empty). On every reset restores `_gameplayStartState`, steps `rng.Next(0, MaxJitterFrames + 1)` frames with `GameBoyButtons.None`, reads initial `GameBoyRamState`, resets `FramePreprocessor`, and zeroes `Steps` / `StepsSinceLastScore`.
- `GameBoyEnvironment.Step(int actionIndex)`: validates `0 <= actionIndex < ActionButtons.Count`, holds `ActionButtons[actionIndex]` for `ActionHoldFrames` frames and `None` for remaining `FrameSkip - ActionHoldFrames` frames, reads `GameBoyRamState` (wrapping out-of-range/read failures with `ErrorCodes.GbMemoryReadFailed`), computes `deltaScore = Math.Max(0, current.Score - _lastScore)`, updates `_stepsSinceLastScore`, updates `FramePreprocessor`, and returns `StepOutcome(reward, terminated: current.IsGameOver, truncated: !current.IsGameOver && (steps >= MaxSteps || starvation), steps, ReachedGoal: false)`.
- `GetVectorObservation()` returns `current.VectorFeatures ?? [LastScore / 100f, _isGameOver ? 0f : 1f]`.

- [ ] **Step 4: Run tests to verify pass**

Run: `dotnet test --filter GameBoyEnvironmentTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/GameTrainer.GameBoy/GameBoyGameProfile.cs src/GameTrainer.GameBoy/GameBoyEnvironment.cs tests/GameTrainer.Tests/GameBoy/GameBoyEnvironmentTests.cs
git commit -m "feat: implement GameBoyGameProfile and GameBoyEnvironment adapter`n`nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

---

### Task 4: Thin C# P/Invoke `LibretroGameBoyCore` (`SameBoy` Host)

**Files:**
- Create: `src/GameTrainer.GameBoy/LibretroNative.cs`
- Create: `src/GameTrainer.GameBoy/LibretroGameBoyCore.cs`
- Test: `tests/GameTrainer.Tests/GameBoy/LibretroGameBoyCoreTests.cs`

**Interfaces:**
- Consumes: `IGameBoyCore`, `GameBoyButtons`, `ErrorDiagnostic`, `ErrorCodes`
- Produces:
  - `public sealed class LibretroGameBoyCore : IGameBoyCore`:
    - Constructor: `LibretroGameBoyCore(string coreLibraryPath)`
    - `static string ResolveDefaultCorePath(string? overridePath = null, string? rootDirectory = null)` (checks `overridePath`, `artifacts/emulators/sameboy/sameboy_libretro.{dll|so}`, and `AppContext.BaseDirectory`)
  - `internal static class LibretroPixelConverter`:
    - `static void ConvertXrgb8888ToRgb24(ReadOnlySpan<byte> src, int width, int height, int pitchBytes, Span<byte> dst)`
    - `static void ConvertRgb565ToRgb24(ReadOnlySpan<byte> src, int width, int height, int pitchBytes, Span<byte> dst)`

- [ ] **Step 1: Write failing tests in `tests/GameTrainer.Tests/GameBoy/LibretroGameBoyCoreTests.cs`**

```csharp
[Fact]
public void PixelConverter_ConvertsXrgb8888AndRgb565WithPitchPaddingToRgb24()
{
    // Verify exact RGB24 output for red/green/blue pixels with non-tight pitchBytes
}

[Fact]
public void Constructor_ThrowsGbCoreLoadFailed_ForMissingOrCorruptLibraryPath()
{
    // Missing path and non-binary temp file both throw with ErrorCodes.GbCoreLoadFailed
}

[Fact]
public void ActiveInstanceGuard_ThrowsGbConcurrentInstance_WhenSecondCoreOpened()
{
    // Test internal LibretroInstanceLease helper (and LibretroGameBoyCore) enforces single active instance
    // Second acquire before Dispose throws with ErrorCodes.GbConcurrentInstance; succeeds after Dispose
}
```

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test --filter LibretroGameBoyCoreTests`
Expected: FAIL.

- [ ] **Step 3: Implement `LibretroNative.cs` and `LibretroGameBoyCore.cs`**

- Bind libretro C exports via `NativeLibrary.Load` + `NativeLibrary.GetExport` + `Marshal.GetDelegateForFunctionPointer`:
  - `retro_init`, `retro_deinit`, `retro_set_environment`, `retro_set_video_refresh`, `retro_set_audio_sample`, `retro_set_audio_sample_batch`, `retro_set_input_poll`, `retro_set_input_state`, `retro_load_game`, `retro_unload_game`, `retro_run`, `retro_serialize_size`, `retro_serialize`, `retro_unserialize`, `retro_get_memory_data`, `retro_get_memory_size`.
- Keep all callback delegates in instance fields (pinned for the lifetime of the core until `Dispose()` calls `retro_unload_game`, `retro_deinit`, and `NativeLibrary.Free`).
- Handle `RETRO_ENVIRONMENT_SET_PIXEL_FORMAT` (accept `XRGB8888` and `RGB565`), `RETRO_ENVIRONMENT_GET_SYSTEM_DIRECTORY` / `GET_SAVE_DIRECTORY`, `RETRO_ENVIRONMENT_GET_CAN_DUPE` (`true`), and `RETRO_ENVIRONMENT_GET_LOG_INTERFACE` (no-op logger).
- Map `GameBoyButtons` to `RETRO_DEVICE_ID_JOYPAD_*` in `input_state` callback.
- Use `RETRO_MEMORY_SYSTEM_RAM` (`2`) for `ReadWram()`; wrap null/zero-size with `ErrorCodes.GbMemoryReadFailed`.
- Enforce single active instance using an `Interlocked` lease (`LibretroInstanceLease`) so concurrent instances throw `ErrorCodes.GbConcurrentInstance`.

- [ ] **Step 4: Run tests to verify pass**

Run: `dotnet test --filter LibretroGameBoyCoreTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/GameTrainer.GameBoy/LibretroNative.cs src/GameTrainer.GameBoy/LibretroGameBoyCore.cs tests/GameTrainer.Tests/GameBoy/LibretroGameBoyCoreTests.cs
git commit -m "feat: add thin P/Invoke LibretroGameBoyCore host for SameBoy`n`nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

---

### Task 5: MIT Snake ROM, `GbSnakeProfile`, `GbSnakeDescriptor`, and `scripts/setup-gameboy.ps1`

**Files:**
- Create: `roms/gb-snake/snake.gb` (pinned MIT homebrew Game Boy Snake ROM)
- Create: `roms/gb-snake/LICENSE` & `roms/gb-snake/README.md` (upstream URL, commit/release tag, SHA-256, verified WRAM address map)
- Create: `scripts/setup-gameboy.ps1` (fetches/verifies pinned `sameboy_libretro` binary + MIT license into `artifacts/emulators/sameboy/`, supports `-CorePath`)
- Create: `src/GameTrainer.GameBoy/Snake/GbSnakeProfile.cs`
- Create: `src/GameTrainer.GameBoy/Snake/GbSnakeDescriptor.cs`
- Test: `tests/GameTrainer.Tests/GameBoy/GbSnakeProfileTests.cs`

**Interfaces:**
- Consumes: `GameBoyGameProfile`, `GameBoyEnvironment`, `LibretroGameBoyCore`, `IGameDescriptor`
- Produces:
  - `public static class GbSnakeProfile`:
    - `public const string GameId = "gb-snake";`
    - `public static GameBoyGameProfile Create()`
    - `public static GameBoyRamState ReadWramState(ReadOnlySpan<byte> wram)` (pure function reading verified score + game-over offsets)
  - `public sealed class GbSnakeDescriptor(string? romPath = null, string? corePath = null, Func<IGameBoyCore>? coreFactory = null) : IGameDescriptor`
  - `public static class GameBoyGames { IReadOnlyList<IGameDescriptor> All; IGameDescriptor? FindById(string id); }`

- [ ] **Step 1: Provision MIT Snake ROM + inspect/verify its WRAM addresses and write `scripts/setup-gameboy.ps1`**

- Fetch the MIT-licensed Game Boy Snake ROM (`reini1305/gb_snake` release or compiled from its MIT source) into `roms/gb-snake/snake.gb`, record its exact SHA-256 and `LICENSE` in `roms/gb-snake/`.
- Verify exact WRAM offsets for `score` and `gameOver` and boot sequence (frames to splash + Start press to active gameplay) directly against `sameboy_libretro` and document them in `roms/gb-snake/README.md`.
- Write `scripts/setup-gameboy.ps1` to download/verify pinned `sameboy_libretro` (Windows x64 / Linux x64) + SameBoy MIT `LICENSE` into `artifacts/emulators/sameboy/`, with `-CorePath` local override and explicit SHA-256 check.

- [ ] **Step 2: Write failing tests in `tests/GameTrainer.Tests/GameBoy/GbSnakeProfileTests.cs`**

```csharp
[Fact]
public void GbSnakeProfile_ReadWramState_ParsesScoreAndGameOverCorrectly()
{
    // Synthetic WRAM buffer with known offsets -> verifies Score and IsGameOver
}

[Fact]
public void GbSnakeDescriptor_ThrowsGbRomInvalid_WhenRomPathMissing()
{
    // Missing ROM path throws with ErrorCodes.GbRomInvalid
}

[Fact]
public void GbSnakeRealCore_SmokeTest_BootsAndStepsWhenCoreProvisioned()
{
    // If default SameBoy core is not present in artifacts/emulators/sameboy, return early cleanly (never fail unit CI)
    // When present: Reset(), step 20 actions, verify non-blank 4x36x40 visual frame and finite rewards
}
```

- [ ] **Step 3: Implement `GbSnakeProfile`, `GbSnakeDescriptor`, and `GameBoyGames`**

- `GbSnakeProfile.Create()` defines 4 actions (`Up`, `Down`, `Left`, `Right`), `AppleReward = 1.0f`, `DeathPenalty = -1.0f`, `StepPenalty = -0.005f`, `MaxSteps = 500`, `StarvationLimit = 150`, verified `FrameSkip`, `ActionHoldFrames`, `MaxJitterFrames`, and `BootSequence`.
- `GbSnakeDescriptor` resolves `roms/gb-snake/snake.gb` by default (walking up to repo root or `AppContext.BaseDirectory`), validates ROM header/bytes (`ErrorCodes.GbRomInvalid`), and constructs `GameBoyEnvironment`.

- [ ] **Step 4: Run tests (including real-core smoke test after running `scripts/setup-gameboy.ps1`)**

Run: `.\scripts\setup-gameboy.ps1` then `dotnet test --filter GbSnakeProfileTests`
Expected: PASS (both unit tests and real-core smoke test pass).

- [ ] **Step 5: Commit**

```powershell
git add roms/gb-snake/ scripts/setup-gameboy.ps1 src/GameTrainer.GameBoy/Snake/ tests/GameTrainer.Tests/GameBoy/GbSnakeProfileTests.cs
git commit -m "feat: add MIT Game Boy Snake ROM, GbSnakeProfile, and SameBoy setup script`n`nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

---

### Task 6: Runner & GUI Registration + `v1.1` Snake Benchmark & Offline Playback

**Files:**
- Modify: `src/GameTrainer.Runner/GameTrainer.Runner.csproj` (add reference to `GameTrainer.GameBoy`)
- Modify: `src/GameTrainer.Gui/GameTrainer.Gui.csproj` (add reference to `GameTrainer.GameBoy`)
- Modify: `src/GameTrainer.Runner/RunnerCommand.cs` (discover `GameBoyGames`, parse `--rom` / `--core`, dispatch `v1.1` subcommand)
- Create: `src/GameTrainer.Runner/V11SnakeCommand.cs`
- Modify: `src/GameTrainer.Gui/App.cs` and `src/GameTrainer.Gui/DashboardViewModel.cs` (include `GameBoyGames.All` in available descriptors)
- Test: `tests/GameTrainer.Tests/Runner/V11SnakeCommandTests.cs`

**Interfaces:**
- Consumes: `GbSnakeDescriptor`, `GameBoyGames`, `GameBoyEnvironment`, `GenerationalPpoTrainer`, `CatalogStore`, `TrainingConfig`
- Produces:
  - CLI: `dotnet run --project .\src\GameTrainer.Runner -c Release -- v1.1 [--version <name>] [--episodes <n>] [--catalog <dir>] [--rom <path>] [--core <path>]`
  - Outputs: `artifacts/benchmarks/<version>/report.json` (seeds, mean apples, random baseline, pass/fail against `>= 3.0` & `> 3x` random), `artifacts/benchmarks/<version>/playback.html` (offline canvas player showing 160x144 Snake frames, actions, apples, death/truncation), and catalog runs under `artifacts/runs/gb-snake/<version>-seed-1..5/`.

- [ ] **Step 1: Write failing tests in `tests/GameTrainer.Tests/Runner/V11SnakeCommandTests.cs`**

```csharp
[Fact]
public void RunnerCommand_ParsesGbSnakeAndRomCoreOptions()
{
    // --game gb-snake --modality Visual --mode Scratch --rom foo.gb --core bar.dll
}

[Fact]
public void V11SnakeCommand_WithFakeCore_WritesReportJsonPlaybackHtmlAndCatalogRuns()
{
    // Inject fake core factory, run 5 seeds x 2 episodes, eval 3 episodes
    // Verify report.json schema, playback.html contains embedded frame data, catalog.json has 5 gb-snake runs
    // Verify re-running same version returns exit code 1 with ErrorCodes.BenchmarkAlreadyExists (no overwrite)
}
```

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test --filter V11SnakeCommandTests`
Expected: FAIL.

- [ ] **Step 3: Implement `V11SnakeCommand.cs` and wire Runner + GUI game discovery**

- Mirror `V1Command.cs` structure (non-overwrite guard, deterministic seeds 1..5, checkpoint save + reload into fresh `ModularPolicy` for held-out evaluation, uniform-random baseline comparison, `report.json`, and self-contained offline `playback.html`).
- Ensure `GameTrainer.Gui` discovers `[..BuiltInGames.All, ..GameBoyGames.All]` so `gb-snake` can be inspected and registered cleanly without needing the native core just to view saved runs in the GUI.

- [ ] **Step 4: Run full test suite**

Run: `dotnet test --verbosity minimal`
Expected: PASS (all existing + new unit tests pass).

- [ ] **Step 5: Commit**

```powershell
git add src/GameTrainer.Runner/ src/GameTrainer.Gui/ tests/GameTrainer.Tests/Runner/V11SnakeCommandTests.cs
git commit -m "feat: wire gb-snake into Runner/GUI and add v1.1 benchmark with offline playback`n`nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

---

### Task 7: Real-Core Qualification Run & Verification

**Files:**
- Modify (if hyperparameter/frame-skip tuning needed): `src/GameTrainer.GameBoy/Snake/GbSnakeProfile.cs`, `src/GameTrainer.Runner/V11SnakeCommand.cs`
- Verify: `artifacts/benchmarks/v1.1/report.json`, `artifacts/benchmarks/v1.1/playback.html`

- [ ] **Step 1: Run a quick 1-seed smoke run on the real SameBoy core**

Run: `dotnet run --project .\src\GameTrainer.Runner -c Release -- v1.1 --version smoke-snake --episodes 100`
Expected: Completes cleanly, prints non-zero FPS and finite rewards, generates viewable `playback.html` showing active Snake gameplay (not title screen).

- [ ] **Step 2: Tune frame-skip / PPO config if needed and run the full 5-seed `v1.1` qualification**

Run: `dotnet run --project .\src\GameTrainer.Runner -c Release -- v1.1 --version v1.1`
Expected: Exit code `0`, completes within ~5–15 min on CPU, aggregate mean apples >= `3.0` and `> 3x` uniform-random baseline, all 5 reloaded checkpoints evaluated cleanly.

- [ ] **Step 3: Run full `dotnet test` suite and verify zero regressions**

Run: `dotnet test --configuration Release --verbosity minimal`
Expected: PASS (all tests including v1.0 GridWorld tests pass).

- [ ] **Step 4: Commit any tuning adjustments**

```powershell
git status --short
# If tuning files changed:
git add src/GameTrainer.GameBoy/Snake/GbSnakeProfile.cs src/GameTrainer.Runner/V11SnakeCommand.cs
git commit -m "tune: qualify 5-seed pixel-only Game Boy Snake v1.1 run`n`nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

---

### Task 8: 3Blue1Brown-Style v1.1 UML & Sequence Diagrams + Docs Update

**Files:**
- Create: `docs/diagrams/v1.1-gameboy-snake.html` (standalone dark-theme 3Blue1Brown-styled SVG UML class diagram + step-by-step sequence diagram with legend: **New in v1.1** in bright teal `#83c167`, **Updated in v1.1** in gold `#f0ac5f`, **Unchanged from v1.0** in 3B1B blue `#58c4dd`, on `#0f172a` deep navy canvas)
- Modify: `README.md` (add v1.1 Game Boy Snake quick-start, SameBoy setup command, recorded v1.1 results, and link to `docs/diagrams/v1.1-gameboy-snake.html`)
- Modify: `docs/walkthrough.md` (add v1.1 section linking to the 3Blue1Brown visual diagrams)
- Modify: `docs/TURNOVER.md` (update current state for v1.1 and next step)

- [ ] **Step 1: Create `docs/diagrams/v1.1-gameboy-snake.html`**

- Self-contained offline HTML (no external CDN fonts/scripts required) with clean typography and two crisp SVG diagrams:
  1. **UML Class & Project Diagram (v1.0 -> v1.1 Diff View):** Shows `GameTrainer.Core`, `GameTrainer.GameBoy` (`IGameBoyCore`, `LibretroGameBoyCore`, `FramePreprocessor`, `GameBoyGameProfile`, `GameBoyEnvironment`, `GbSnakeDescriptor`), `GameTrainer.Brain`, `GameTrainer.Runner`, and `GameTrainer.Gui` with color-coded New / Updated / Unchanged badges and plain-English 1-line captions.
  2. **Sequence Diagram (One Snake Training Step & Save-State Reset):** Shows `Runner -> Trainer -> GameBoyEnvironment -> LibretroGameBoyCore (SameBoy) -> FramePreprocessor -> ModularPolicy -> CatalogStore -> GUI`.

- [ ] **Step 2: Update `README.md`, `docs/walkthrough.md`, and `docs/TURNOVER.md`**

- Document the recorded v1.1 Snake benchmark result, `scripts/setup-gameboy.ps1`, `v1.1` CLI command, and link directly to `docs/diagrams/v1.1-gameboy-snake.html`.

- [ ] **Step 3: Verify `dotnet test` still passes and commit**

Run: `dotnet test --verbosity minimal`
Expected: PASS.

```powershell
git add docs/diagrams/v1.1-gameboy-snake.html README.md docs/walkthrough.md docs/TURNOVER.md
git commit -m "docs: add 3Blue1Brown-style v1.1 UML/sequence diagrams and update docs`n`nCo-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```
