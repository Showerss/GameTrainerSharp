using System.Buffers.Binary;
using GameTrainer.GameBoy;

namespace GameTrainer.Tests.GameBoy;

/// <summary>
/// Deterministic in-memory <see cref="IGameBoyCore"/> test double with configurable WRAM,
/// framebuffer generation, save-state round-tripping, and frame/button history.
/// </summary>
public sealed class FakeGameBoyCore : IGameBoyCore
{
    private const int HeaderSize = sizeof(int) * 2;
    private readonly byte[] _framebuffer = new byte[IGameBoyCore.ScreenWidth * IGameBoyCore.ScreenHeight * 3];

    /// <summary>Initializes a new <see cref="FakeGameBoyCore"/> with the specified WRAM size.</summary>
    /// <param name="wramSize">Size of the simulated WRAM buffer in bytes (default 8192).</param>
    public FakeGameBoyCore(int wramSize = 8192)
    {
        Wram = new byte[wramSize];
    }

    /// <summary>Gets the mutable simulated WRAM buffer.</summary>
    public byte[] Wram { get; }

    /// <summary>Gets the mutable simulated 160x144 RGB24 framebuffer.</summary>
    public byte[] Framebuffer => _framebuffer;

    /// <summary>Gets the most recently loaded ROM bytes, if any.</summary>
    public byte[]? LoadedRom { get; private set; }

    /// <summary>Gets the currently held joypad buttons.</summary>
    public GameBoyButtons CurrentButtons { get; private set; }

    /// <summary>Gets the total number of stepped frames since construction or last loaded state.</summary>
    public int FrameCount { get; private set; }

    /// <summary>Gets the history of button masks active on each stepped frame.</summary>
    public List<GameBoyButtons> ButtonHistory { get; } = [];

    /// <summary>Gets a value indicating whether <see cref="Dispose"/> has been called.</summary>
    public bool IsDisposed { get; private set; }

    /// <summary>
    /// Gets or sets an optional hook invoked on every <see cref="StepFrame"/> call after incrementing
    /// <see cref="FrameCount"/> and recording <see cref="CurrentButtons"/>.
    /// </summary>
    public Action<FakeGameBoyCore>? OnStepFrame { get; set; }

    /// <summary>
    /// Gets or sets an optional framebuffer generator invoked on <see cref="CopyFramebufferRgb24"/>.
    /// When null, <see cref="Framebuffer"/> is copied directly.
    /// </summary>
    public Action<Span<byte>, int, GameBoyButtons>? FramebufferGenerator { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="SaveState"/> should return an empty array
    /// to simulate a core save-state failure.
    /// </summary>
    public bool ReturnEmptySaveState { get; set; }

    /// <summary>Fills the entire simulated RGB24 framebuffer with a solid color.</summary>
    public void FillFramebuffer(byte r, byte g, byte b)
    {
        for (var i = 0; i < _framebuffer.Length; i += 3)
        {
            _framebuffer[i] = r;
            _framebuffer[i + 1] = g;
            _framebuffer[i + 2] = b;
        }
    }

    /// <inheritdoc />
    public void LoadRom(ReadOnlySpan<byte> romBytes)
    {
        LoadedRom = romBytes.ToArray();
    }

    /// <inheritdoc />
    public void SetButtons(GameBoyButtons buttons)
    {
        CurrentButtons = buttons;
    }

    /// <inheritdoc />
    public void StepFrame()
    {
        FrameCount++;
        ButtonHistory.Add(CurrentButtons);
        OnStepFrame?.Invoke(this);
    }

    /// <inheritdoc />
    public ReadOnlySpan<byte> ReadWram() => Wram;

    /// <inheritdoc />
    public void CopyFramebufferRgb24(Span<byte> destination)
    {
        if (destination.Length < _framebuffer.Length)
        {
            throw new ArgumentException(
                $"Destination buffer must be at least {_framebuffer.Length} bytes, got {destination.Length}.",
                nameof(destination));
        }

        if (FramebufferGenerator is not null)
        {
            FramebufferGenerator(destination[.._framebuffer.Length], FrameCount, CurrentButtons);
            return;
        }

        _framebuffer.CopyTo(destination);
    }

    /// <inheritdoc />
    public byte[] SaveState()
    {
        if (ReturnEmptySaveState)
        {
            return [];
        }

        var state = new byte[HeaderSize + Wram.Length + _framebuffer.Length];
        BinaryPrimitives.WriteInt32LittleEndian(state.AsSpan(0, 4), FrameCount);
        BinaryPrimitives.WriteInt32LittleEndian(state.AsSpan(4, 4), (int)CurrentButtons);
        Wram.CopyTo(state, HeaderSize);
        _framebuffer.CopyTo(state, HeaderSize + Wram.Length);
        return state;
    }

    /// <inheritdoc />
    public void LoadState(ReadOnlySpan<byte> state)
    {
        var expectedLength = HeaderSize + Wram.Length + _framebuffer.Length;
        if (state.Length != expectedLength)
        {
            throw new InvalidOperationException(
                $"Invalid fake save-state length {state.Length}; expected {expectedLength}.");
        }

        FrameCount = BinaryPrimitives.ReadInt32LittleEndian(state[..4]);
        CurrentButtons = (GameBoyButtons)BinaryPrimitives.ReadInt32LittleEndian(state.Slice(4, 4));
        state.Slice(HeaderSize, Wram.Length).CopyTo(Wram);
        state.Slice(HeaderSize + Wram.Length, _framebuffer.Length).CopyTo(_framebuffer);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        IsDisposed = true;
    }
}
