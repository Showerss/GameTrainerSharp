namespace GameTrainer.GameBoy;

/// <summary>
/// Bitmask representing the standard Game Boy joypad buttons.
/// </summary>
[Flags]
public enum GameBoyButtons
{
    /// <summary>No buttons pressed.</summary>
    None = 0,

    /// <summary>D-pad Right.</summary>
    Right = 1,

    /// <summary>D-pad Left.</summary>
    Left = 2,

    /// <summary>D-pad Up.</summary>
    Up = 4,

    /// <summary>D-pad Down.</summary>
    Down = 8,

    /// <summary>A button.</summary>
    A = 16,

    /// <summary>B button.</summary>
    B = 32,

    /// <summary>Select button.</summary>
    Select = 64,

    /// <summary>Start button.</summary>
    Start = 128
}
