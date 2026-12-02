namespace GameTrainer.GameBoy;

/// <summary>
/// Abstraction over a headless Game Boy emulator core capable of stepping frames,
/// exposing WRAM and RGB24 framebuffers, and saving/restoring emulator state.
/// </summary>
public interface IGameBoyCore : IDisposable
{
    /// <summary>Native Game Boy LCD screen width in pixels.</summary>
    const int ScreenWidth = 160;

    /// <summary>Native Game Boy LCD screen height in pixels.</summary>
    const int ScreenHeight = 144;

    /// <summary>Loads a Game Boy ROM image into the emulator core.</summary>
    /// <param name="romBytes">Raw ROM image bytes.</param>
    void LoadRom(ReadOnlySpan<byte> romBytes);

    /// <summary>Sets the currently held joypad button state for subsequent frames.</summary>
    /// <param name="buttons">Bitmask of buttons to hold.</param>
    void SetButtons(GameBoyButtons buttons);

    /// <summary>Advances emulation by a single video frame.</summary>
    void StepFrame();

    /// <summary>Returns a read-only view of the emulated system work RAM (WRAM).</summary>
    ReadOnlySpan<byte> ReadWram();

    /// <summary>Copies the current 160x144 RGB24 framebuffer into <paramref name="destination"/>.</summary>
    /// <param name="destination">Target buffer of at least <c>ScreenWidth * ScreenHeight * 3</c> bytes.</param>
    void CopyFramebufferRgb24(Span<byte> destination);

    /// <summary>Serializes the current emulator state into a byte array.</summary>
    byte[] SaveState();

    /// <summary>Restores the emulator to a previously serialized state.</summary>
    /// <param name="state">Serialized state buffer produced by <see cref="SaveState"/>.</param>
    void LoadState(ReadOnlySpan<byte> state);
}
