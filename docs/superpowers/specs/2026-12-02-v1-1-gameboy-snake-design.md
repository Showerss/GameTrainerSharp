# GameTrainerSharp v1.1 — Game Boy Emulator Backend & Snake Design

Date: 2026-12-02
Status: Approved

---

## 1. Intent & Why

In v1.0, GameTrainerSharp proved its core RL loop, persistence (`CatalogStore`), and Win2000 observatory on a hand-coded C# GridWorld simulator. Going forward, the user wants **all newly trained games to run inside a headless Game Boy emulator** rather than hand-coded C# simulators.

Why this matters:
- **Training speed & resets:** Headless emulation steps thousands of frames per second without waiting for wall-clock 60 FPS, and resets episodes in milliseconds via save-state restore instead of navigating menus.
- **Direct RAM + pixel access:** Emulators expose both the rendered 160x144 screen (for pixel-only visual agents) and WRAM (for exact reward/game-over detection now, and fast RAM-based Vector teachers in future versions).
- **Real progression toward larger games:** Building a clean Game Boy backend for Snake in v1.1 establishes the exact infrastructure needed for future Game Boy titles (Tetris, Pokémon Red, etc.).
- **Why Snake first:** Unlike GridWorld (where 4 coordinates describe the entire state), Snake has a growing tail that acts as a dynamic self-obstacle. The visual agent must track its entire body on screen and avoid trapping itself.

---

## 2. Goals, Non-Goals, and Anti-Goals

### Goals
1. **Reusable Game Boy emulator host (`GameTrainer.GameBoy`):**
   - Clean `IGameBoyCore` interface abstracting frame stepping, joypad input, 160x144 framebuffer capture, WRAM reads, and in-memory save-state capture/restore.
   - Thin C# P/Invoke libretro host targeting the MIT-licensed **SameBoy** core (includes open-source reverse-engineered DMG/GBC boot ROMs, so no Nintendo BIOS files are required).
   - Explicit operational error diagnostics via `ErrorDiagnostic` / `ErrorCodes` for missing/unloadable core binaries, missing/invalid ROMs, save-state failures, and invalid RAM reads.
2. **Dual-modal `IGameEnvironment` adapter (`GameBoyEnvironment`):**
   - Implements the existing `IGameEnvironment` contract with only small, **backward-compatible** additions to `GameTrainer.Core`, `GameTrainer.Brain`, `CatalogStore`, and `GameTrainer.Gui` (v1.0 GridWorld behavior and tests stay 100% intact).
   - Fixes the `Terminated` vs. `GoalRate` semantic conflict: `StepOutcome` gains an optional `bool? ReachedGoal = null` (defaulting to `Terminated` when omitted so GridWorld v1.0 is unchanged, while Snake explicitly sets `ReachedGoal: false` on death or tracks score/success cleanly).
   - Driven by a pure, data-oriented `GameBoyGameProfile` (ROM metadata, action-to-button mapping, frame-skip count, observation preprocessing config, and a pure RAM-to-step-outcome evaluator).
   - Supports instant episode reset by restoring a captured gameplay-start save state (skipping boot/splash/title screens), plus RNG-seeded variability (e.g., variable no-op frames before episode start so food spawn RNG varies across episodes).
   - Preprocesses 160x144 native frames into compact normalized CHW `VisualFrame` tensors (with frame stacking so movement direction is observable from pixels).
3. **First emulated game — Game Boy Snake (`gb-snake`):**
   - Uses an MIT-licensed open-source Game Boy Snake ROM (default candidate: `reini1305/gb_snake`, compiled/pinned with attribution, plus `--rom <path>` override support).
   - Pixel-only visual training milestone (matching v1.0's scope): minimal RAM reads solely for score, apple-eaten delta, and game-over state; `GetVectorObservation()` returns a minimal valid placeholder (e.g., `[score, alive]` or zero-sized/minimal vector per `EnvironmentSpec`) while keeping the seam open for a full RAM Vector teacher in v1.2.
   - Reproducible CLI training & qualification workflow (`GameTrainer.Runner`) that trains visual-from-scratch policies across 5 seeds, evaluates reloaded checkpoints against a uniform-random baseline, writes `report.json`, and generates offline `playback.html` showing actual Snake frames, actions, and outcomes.
   - Registered in game discovery so `GameTrainer.Gui` displays `gb-snake` runs, metrics, and logs alongside GridWorld.
4. **Fast, cross-platform testing:**
   - All unit tests run against an in-memory fake `IGameBoyCore` so `dotnet test` remains fast (<5s), deterministic, and requires no native core download on developer machines or CI.
   - Real-core integration tests run when the pinned `SameBoy` native binary and Snake ROM are provisioned (with a deterministic setup script and SHA-256 verification).
5. **Versioned visual diagrams (3Blue1Brown style):**
   - Add a dedicated v1.1 visual guide (`docs/diagrams/v1.1-gameboy-snake.md` or standalone dark-theme HTML/SVG diagrams) with a **UML class diagram** and **step-by-step sequence diagram** styled in a clean 3Blue1Brown-inspired dark palette (deep navy/slate background, bright blue/teal/gold highlights) that visually calls out what is **new** vs **updated** vs **unchanged** from v1.0. Every future version will follow this same pattern.

### Non-Goals (Deferred Beyond v1.1)
- **RAM-based Vector teacher / `CoachAndCopyHead` on Snake:** Deferred to v1.2 (user explicitly chose pixel-only proof for v1.1).
- **Commercial ROMs (Pokémon Red, Tetris, etc.):** Never bundled; commercial ROM support is user-supplied `--rom` in future versions.
- **Live desktop window capture (`GameTrainer.Live` / LibreMines):** Remains deferred.
- **Parallel multi-instance vectorized emulator stepping:** Single-instance headless stepping in v1.1; multi-instance parallelism is a future performance upgrade.
- **Portable Windows ZIP release signoff:** Remains experimental/RC.

### Anti-Goals
- Breaking any v1.0 GridWorld behavior, `v1` qualification command, `CatalogStore` format, or the 232 existing tests.
- Introducing a GPL-licensed emulator core (e.g., Gambatte is GPLv2; SameBoy is MIT and matches GameTrainerSharp's MIT license).
- Requiring the RL agent to press Start through title/menu screens on every reset.
- Making `dotnet test` fail or hang if the native core binary has not been downloaded yet.

---

## 3. Approaches Considered

### Approach 1 (Selected): Thin C# P/Invoke host over native Game Boy libretro core (`SameBoy`) behind `IGameBoyCore`
- **How:** Define `IGameBoyCore` in a new `GameTrainer.GameBoy` project. Implement `LibretroGameBoyCore` using standard libretro C ABI (`retro_init`, `retro_load_game`, `retro_run`, `retro_serialize_size`/`retro_serialize`/`retro_unserialize`, `retro_get_memory_data`, video/input callbacks) targeting `sameboy_libretro.dll` (Windows x64) / `sameboy_libretro.so` (Linux x64).
- **Tradeoffs:** Requires managing a pinned native core binary (download/build script + SHA-256 + MIT license notice) and careful P/Invoke memory/delegate pinning.
- **Why chosen:** Native C speed (thousands of FPS headless), high hardware accuracy (ready for Pokémon Red later), built-in save states and direct WRAM access, MIT license with built-in boot ROMs.

### Approach 2 (Rejected): Pure C# Game Boy core (embed/adapt `CoreBoy`)
- **How:** Bring MIT-licensed C# `CoreBoy` source into `GameTrainer.GameBoy` and add save-state serialization in C#.
- **Tradeoffs:** Zero native binary management, but significantly slower than native C for multi-million-step runs and requires building/maintaining save-state serialization and emulator accuracy fixes ourselves.

### Approach 3 (Rejected): Python / `PyBoy` subprocess bridge
- **How:** Run `PyBoy` in a Python child process and stream frames/RAM/actions over IPC.
- **Tradeoffs:** Adds Python runtime dependency, per-step IPC overhead, and breaks the pure .NET 10 single-stack architecture.

---

## 4. Architecture & Decisions

### Decisions Made by User
- **Platform:** Game Boy (DMG/GBC) emulator backend; all new trained games going forward will be emulator-based.
- **Approach:** Approach 1 — native Game Boy libretro core behind a C# `IGameBoyCore` seam.
- **v1.1 Scope:** Option 2 — pixel-only Visual-from-scratch proof on Game Boy Snake with minimal RAM reads for reward and game-over (RAM-based Vector teacher deferred to v1.2).

### Proposed Technical Design (Agent Calls — Reviewable by User)
1. **New project `src/GameTrainer.GameBoy`:**
   - `IGameBoyCore : IDisposable`:
     - `void LoadRom(byte[] romBytes)`
     - `void SetButtons(GameBoyButtons buttons)` (flags enum: Up, Down, Left, Right, A, B, Start, Select)
     - `void StepFrame()`
     - `ReadOnlySpan<byte> ReadWram()` (or `byte ReadRam(ushort address)` reading WRAM `0xC000–0xDFFF` / HRAM)
     - `void CopyFramebufferRgb24(Span<byte> destination)` (160x144x3)
     - `byte[] SaveState()` / `void LoadState(ReadOnlySpan<byte> state)`
   - `LibretroGameBoyCore : IGameBoyCore`:
     - Uses `NativeLibrary.Load` with explicit search order (configured path -> `artifacts/emulators/sameboy/` -> app base dir).
     - Pins all libretro callback delegates for the core's lifetime (avoids GC relocation crashes).
     - Supports XRGB8888 / RGB565 libretro pixel formats and normalizes to RGB24.
     - Enforces single-instance safety (libretro cores hold global C state per loaded library; `LibretroGameBoyCore` guards against concurrent overlapping instances in the same process).
   - `FramePreprocessor` (pure functional core):
     - Crops/downsamples 160x144 RGB24 to grayscale `40x36` (exact 4x4 box downsample, clean integer ratio) and maintains a ring buffer of the last **4 frames** -> `VisualFrame(Channels: 4, Height: 36, Width: 40)` normalized to `[0, 1]`.
     - Frame stacking lets `VisualEncoder` infer snake heading/velocity directly from pixels.
   - `GameBoyEnvironment : IGameEnvironment`:
     - Constructed with `IGameBoyCore`, `GameBoyGameProfile`, ROM bytes, and optional `Random` for episode-start jitter.
     - On first initialization (or via a bundled/pre-recorded boot sequence), advances past the title screen (e.g., pressing Start) and snapshots the gameplay-start save state in memory.
     - `Reset()` calls `LoadState(startState)`, then runs `rng.Next(0, maxJitterFrames)` no-op/pre-start frames so the Game Boy's internal RNG timer (`DIV` register) produces varied food positions across episodes, clears/fills the 4-frame stack, and reads initial RAM state.
     - `Step(int actionIndex)` holds the mapped button for `profile.ActionHoldFrames` and steps `profile.FrameSkip` frames (aligned to Snake's movement tick), checks RAM for score delta and game-over, updates the frame stack, and returns `StepOutcome(Reward, Terminated, Truncated)`.
2. **Game Boy Snake profile (`GbSnakeProfile` / `GbSnakeDescriptor`):**
   - **Actions (4 discrete):** `0 = Up`, `1 = Down`, `2 = Left`, `3 = Right` (matches GridWorld's 4-action space).
   - **ROM:** Pinned MIT-licensed homebrew Game Boy Snake ROM (`reini1305/gb_snake` or a minimal MIT GB Snake ROM verified to expose clean WRAM score + game-over bytes and deterministic gameplay-start boot sequence), with `--rom <path>` CLI override.
   - **Reward shaping (proposal):**
     - `+1.0` per apple eaten (detected via WRAM score increment).
     - `-1.0` on death/game-over (detected via WRAM game-over state).
     - `-0.005` per step (mild time pressure to discourage infinite looping without eating), plus a max-step truncation cap (e.g., 500 steps or `stepsSinceLastApple > 150` starvation truncation).
   - **Vector observation (minimal placeholder for v1.1):** `float[2]` = `[normalizedScore, isAlive]` so `EnvironmentSpec.VectorObservationSize` stays positive and valid if inspected, while v1.1 training runs exclusively in `Visual` modality.
3. **CLI & Qualification (`GameTrainer.Runner`):**
   - Extend game registry so both `BuiltInGames` (GridWorld) and `GameBoyGames` (`gb-snake`) are discoverable via `--game gb-snake`.
   - Add a `v1.1` (or `snake`) benchmark subcommand mirroring `v1`: trains 5 Visual/Scratch seeds on `gb-snake`, reloads each saved `model.pt`, evaluates on held-out seeded episodes alongside a uniform-random baseline, writes `artifacts/benchmarks/v1.1/report.json`, and generates offline `artifacts/benchmarks/v1.1/playback.html` (rendering actual Snake frames).
   - **Qualification bar (proposal):** 5-seed aggregate mean apples eaten >= **3.0** (and strictly > 3x the uniform-random baseline), targeted at a **~5–15 minute** 5-seed CPU run. Non-breaking PPO upgrades to `GenerationalPpoTrainer` (GAE, truncation value-bootstrapping, minibatching, gradient clipping) are permitted as long as all v1.0 GridWorld tests and behavior remain intact.
4. **Native core & ROM provisioning (agent call — approved by user):**
   - Vendor the small MIT-licensed Game Boy Snake `.gb` ROM (~32 KB) in-repo (e.g., `roms/gb-snake/`) alongside its MIT license and attribution, so the ROM is always available offline.
   - Provide `scripts/setup-gameboy.ps1` to download a pinned `sameboy_libretro` binary (Windows x64 / Linux x64) from a versioned release asset into `artifacts/emulators/sameboy/` with SHA-256 verification and its MIT license, plus a `--core <path>` CLI override for local builds.
   - `dotnet test` runs all unit tests with a fake `IGameBoyCore` by default; real-core integration tests run when the provisioned core exists.

---

## 5. What Is Left to the Builder

- Exact WRAM addresses for score and game-over in the chosen MIT Snake ROM (to be verified directly from the ROM's source/symbol map `.sym` and validated with a real-core smoke test).
- Exact `FrameSkip` / `ActionHoldFrames` tuning so one RL step corresponds cleanly to one snake grid move in the ROM.
- Exact PPO hyperparameters (`LearningRate`, `BatchEpisodes`, `TotalEpisodes`, optional `VisualEncoder` capacity tweak if 4x36x40 needs slightly different conv channels) tuned to reliably clear the qualification bar on CPU.
- Exact `libretro` P/Invoke struct/callback layout and `retro_environment_t` command handling required by `SameBoy` (pixel format, log callback, system directory, etc.).
- Exact HTML canvas scaling in `playback.html` for 160x144 (or 40x36) Game Boy frames.
