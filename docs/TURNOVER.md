# GameTrainerSharp — Turnover / Session Handoff

Last updated: 2026-12-02. Read this first when resuming work in a fresh chat.

## How to resume

Paste this into a new session:

> Repo: Showerss/GameTrainerSharp. Read docs/design-plan.md (architecture),
> docs/DESIGN.md (decisions and open questions), and docs/TURNOVER.md (this
> file — current state and next actions). Use user-directed prompts and careful
> planning, tests first, in small slices. Next action is at the bottom of TURNOVER.md.

## Where things stand

- **Working v1 visual milestone done**: `v1` trains five Visual/Scratch
  random-start GridWorld policies, saves/reloads checkpoints, records independent
  evaluation and random baselines, and generates offline playback. The recorded
  `v1.0` run reached 100% (1,200/1,200 goals) versus 54.17% random.
  See README.md and `artifacts\benchmarks\v1.0\report.json`.
- **Milestone 0 done**: solution scaffold, GridWorld, random baselines, CI
  (`.github/workflows/tests.yml`).
- **Generational trainer and dashboard done** (2026-11-08):
  - `IGameEnvironment` dual-modal contract (int actions, vector + visual
    observations per tick), `IGameDescriptor`, `EnvironmentSpec`.
  - `CatalogStore`: `catalog.json` + `runs/<game>/<version>/` with `model.pt`,
    `metrics.jsonl`, `training.log`.
  - `GameTrainer.Brain`: vector/visual encoders + shared 64-dim
    `DecisionHead`; `GenerationalPpoTrainer` with Scratch, Coach, and
    CoachAndCopyHead modes.
  - `GameTrainer.Gui`: Windows 2000-styled Avalonia observatory.
- **Deferred**: Live game window integration and LibreMines; not part of v1.

## Key decisions (summary — details in design-plan.md and DESIGN.md)

- Functional core, imperative shell; two-layer dual-modal seam.
- `Done` = computed (`Terminated || Truncated`).
- GridWorld: 5x5 open grid, -0.01/step +1.0 goal, 25-step cap, observation
  `[agentX, agentY, goalX, goalY]` normalized 0-1, edge bump costs a step
  without movement.
- Generational learning: vector parent coaches a visual child via decaying KL;
  CoachAndCopyHead also transplants the parent's `DecisionHead` weights.
- GridWorld target = >= 95% goal rate over >= 5 seeds; a generation passes if
  it hits target AND lands within 2 points of its parent.

## Working agreement

Follow the **Working agreement with the AI** in `docs/DESIGN.md` for
architecture ownership, tests-first development, and user-directed planning.

- Interaction style the human prefers: **questions asked one at a time, short
  and simple, each with a recommendation tied to the project goals.**

## Current finish line

**v1.0.0 is released (source-only):** GridWorld (`v1` 5-seed pixel-only
benchmark + offline playback), generational PPO trainer, `CatalogStore`, and
Win2000 Avalonia observatory. The portable Windows x64 packager
(`scripts/package-v1.ps1`) remains experimental/RC until its fresh-host, GUI,
and license signoff gates are completed.

**Next milestone (v1.1.0):** Add Snake as a second built-in game in
`GameTrainer.Games` to validate `IGameEnvironment` / `IGameDescriptor` across
multiple games. Live game window integration (LibreMines) remains deferred.
