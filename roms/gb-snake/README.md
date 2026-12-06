# Game Boy Snake ROM (`gb-snake`)

## Source & License

- **Upstream Repository:** https://github.com/reini1305/gb_snake
- **Release Tag:** `2.0`
- **Commit SHA:** `7c5145c2fb40dc123085355a523b07a747cbf497`
- **Download URL:** https://github.com/reini1305/gb_snake/releases/download/2.0/snake.gb
- **License:** MIT License (Copyright (c) 2022 Christian Reinbacher) — full text in [`LICENSE`](LICENSE)
- **File Size:** `32,768` bytes (32 KiB, CGB header title `GB_SNEK`, CGB flag `0xC0`, valid header checksum `0x7A`)
- **SHA-256 (`snake.gb`):** `94F66EC5063B33BEA89ED80ED05334E1655BCC71114D2C9A33A953AA368BB049`

## Verified Boot Sequence (`sameboy_libretro`)

Verified directly against MIT-licensed `sameboy_libretro` (using SameBoy's built-in open-source CGB boot ROM):

1. `None` × 300 frames — completes CGB boot logo and reaches the title screen (`show_title()`).
2. `Start` × 10 frames, then `None` × 30 frames — exits the title screen into the gameplay map (`enable_move == 0`, snake ready at `(9, 8)` facing right).
3. `Start` × 6 frames, then `None` × 2 frames — sets `enable_move = 1` and enters active gameplay (snake begins moving one tile every `UPDATE_SNAKE = 8` frames).

`GbSnakeProfile` inserts nine `Select` taps (2 frames held, 8 released) between steps 2 and 3, using the ROM's built-in
"Select to add" option to put 10 apples on the board (`num_apples`, the single-player maximum).

## Start Layouts (Apple Placement)

The ROM seeds its apple RNG exactly once, at power-on (`initarand(DIV_REG)` in `main.c`), before any save state is
captured. Restoring a save state therefore replays an identical apple board every episode, and post-restore jitter
frames do not change it. To get distinct boards, `GbSnakeProfile.LayoutAdvanceSequence` taps `Select` ten more times on
the map: the tenth tap wraps 10 -> 1 apple and redraws the whole map (re-rolling every apple from the RNG), and the
remaining taps restore 10 apples. Layout `i` is the board after `i` such cycles. Training draws layouts `0..63`
(`GbSnakeProfile.TrainingLayouts`); checkpoint evaluation uses held-out layouts `64..83`
(`GbSnakeProfile.EvaluationLayouts`). A tap released for fewer than 8 frames right after the wrap is dropped on SameBoy.

## Verified WRAM Address Map (`sameboy_libretro`)

All offsets are relative to the start of Game Boy WRAM (`0xC000`, exposed via `RETRO_MEMORY_SYSTEM_RAM`):

| WRAM Offset | GB Address | Symbol (`main.c` / `common.h`) | Type | Meaning |
| --- | --- | --- | --- | --- |
| `0x00C0` | `0xC0C0` | `snakes[0].dir` | `uint8` | Current heading (`0=Right, 1=Left, 2=Up, 3=Down`) |
| `0x00C1` | `0xC0C1` | `snakes[0].prev_dir` | `uint8` | Previous move heading |
| `0x00C2` | `0xC0C2` | `snakes[0].head_x` | `uint8` | Snake head tile X coordinate |
| `0x00C3` | `0xC0C3` | `snakes[0].head_y` | `uint8` | Snake head tile Y coordinate |
| `0x00C4` | `0xC0C4` | `snakes[0].tail_x` | `uint8` | Snake tail tile X coordinate |
| `0x00C5` | `0xC0C5` | `snakes[0].tail_y` | `uint8` | Snake tail tile Y coordinate |
| `0x00C6..0x00C7` | `0xC0C6..0xC0C7` | `snakes[0].score` | `uint16` (LE) | Apples eaten (`0..65534`); underflows to `0xFFFF` (`65535`) on game over after `show_game_over()` |
| `0x0144` | `0xC144` | `num_apples` | `uint8` | Apples on the board (`1..10`); `Select` on the map adds one, wrapping 10 -> 1 with a full board re-roll |
| `0x0149` | `0xC149` | `update` | `uint8` | Frame counter (`0..7`); ticks every VBL and resets to `0` on `move_snake()` |
| `0x014A` | `0xC14A` | `enable_move` | `uint8` | `0` while waiting for Start on map, `1` during active gameplay |
