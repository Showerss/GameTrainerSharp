namespace GameTrainer.GameBoy.Snake;

/// <summary>
/// Game Boy Snake (<c>gb-snake</c>) profile definition and pure WRAM state decoder
/// for the vendored MIT-licensed <c>reini1305/gb_snake</c> v2.0 ROM.
/// </summary>
public static class GbSnakeProfile
{
    /// <summary>Stable lowercase game identifier for Game Boy Snake.</summary>
    public const string GameId = "gb-snake";

    /// <summary>WRAM offset (<c>0xC0C0</c>) of <c>snakes[0].dir</c>.</summary>
    public const int SnakeDirectionOffset = 0x00C0;

    /// <summary>WRAM offset (<c>0xC0C1</c>) of <c>snakes[0].prev_dir</c>.</summary>
    public const int SnakePrevDirectionOffset = 0x00C1;

    /// <summary>WRAM offset (<c>0xC0C2</c>) of <c>snakes[0].head_x</c>.</summary>
    public const int SnakeHeadXOffset = 0x00C2;

    /// <summary>WRAM offset (<c>0xC0C3</c>) of <c>snakes[0].head_y</c>.</summary>
    public const int SnakeHeadYOffset = 0x00C3;

    /// <summary>WRAM offset (<c>0xC0C4</c>) of <c>snakes[0].tail_x</c>.</summary>
    public const int SnakeTailXOffset = 0x00C4;

    /// <summary>WRAM offset (<c>0xC0C5</c>) of <c>snakes[0].tail_y</c>.</summary>
    public const int SnakeTailYOffset = 0x00C5;

    /// <summary>WRAM offset (<c>0xC0C6</c>) of the low byte of <c>snakes[0].score</c> (uint16 little-endian).</summary>
    public const int ScoreLowOffset = 0x00C6;

    /// <summary>WRAM offset (<c>0xC0C7</c>) of the high byte of <c>snakes[0].score</c> (uint16 little-endian).</summary>
    public const int ScoreHighOffset = 0x00C7;

    /// <summary>WRAM offset (<c>0xC149</c>) of the <c>update</c> frame counter (<c>0..7</c>).</summary>
    public const int UpdateCounterOffset = 0x0149;

    /// <summary>WRAM offset (<c>0xC14A</c>) of <c>enable_move</c> (<c>0</c> waiting for Start, <c>1</c> active).</summary>
    public const int EnableMoveOffset = 0x014A;

    /// <summary>
    /// Sentinel value (<c>0xFFFF</c>) written to <c>snakes[0].score</c> when <c>show_game_over()</c>
    /// finishes decrementing the score after a collision.
    /// </summary>
    public const ushort GameOverScoreSentinel = 0xFFFF;

    /// <summary>Minimum WRAM buffer length required by <see cref="ReadWramState"/>.</summary>
    public const int MinimumWramLength = ScoreHighOffset + 1;

    /// <summary>
    /// Creates the default <see cref="GameBoyGameProfile"/> for pixel-only Game Boy Snake training.
    /// </summary>
    /// <returns>A configured <see cref="GameBoyGameProfile"/> for <c>gb-snake</c>.</returns>
    public static GameBoyGameProfile Create() =>
        new(
            Id: GameId,
            DisplayName: "Game Boy Snake",
            Description: "Pixel-only Game Boy Snake (MIT homebrew ROM) with 4-direction D-pad control and WRAM score/game-over detection.",
            ActionButtons:
            [
                GameBoyButtons.Up,
                GameBoyButtons.Down,
                GameBoyButtons.Left,
                GameBoyButtons.Right
            ],
            ActionNames: ["Up", "Down", "Left", "Right"],
            FrameSkip: 8,
            ActionHoldFrames: 4,
            MaxJitterFrames: 4,
            MaxSteps: 500,
            StarvationLimit: 150,
            AppleReward: 1.0f,
            DeathPenalty: -1.0f,
            StepPenalty: -0.005f,
            BootSequence:
            [
                new BootStep(GameBoyButtons.None, 300),
                new BootStep(GameBoyButtons.Start, 10),
                new BootStep(GameBoyButtons.None, 30),
                new BootStep(GameBoyButtons.Start, 6),
                new BootStep(GameBoyButtons.None, 2)
            ],
            ReadState: ReadWramState);

    /// <summary>
    /// Pure function that decodes the current Snake score and game-over state from a Game Boy WRAM slice.
    /// </summary>
    /// <param name="wram">Read-only view of Game Boy work RAM starting at <c>0xC000</c>.</param>
    /// <returns>The decoded <see cref="GameBoyRamState"/>.</returns>
    public static GameBoyRamState ReadWramState(ReadOnlySpan<byte> wram)
    {
        if (wram.Length < MinimumWramLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(wram),
                wram.Length,
                $"WRAM buffer must be at least {MinimumWramLength} bytes to read Game Boy Snake state.");
        }

        var rawScore = (ushort)(wram[ScoreLowOffset] | (wram[ScoreHighOffset] << 8));
        if (rawScore == GameOverScoreSentinel)
        {
            return new GameBoyRamState(Score: 0, IsGameOver: true);
        }

        return new GameBoyRamState(Score: rawScore, IsGameOver: false);
    }
}
