using GameTrainer.Live;

namespace GameTrainer.Tests;

internal sealed class DeterministicLiveTiming : ILiveTiming
{
    public TimeSpan Elapsed { get; private set; }

    public void Delay(TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
        Elapsed += duration;
    }
}

internal sealed class RecordingInputSender : IInputSender
{
    public List<string> Sends { get; } = [];
    public void Focus(GameWindow window) => Sends.Add($"Focus:{window.Handle}");
    public void Tap(Key key) => Sends.Add($"Tap:{key}");
    public void Chord(Key modifier, Key key) => Sends.Add($"Chord:{modifier}:{key}");
}

internal sealed class FixedWindowLocator(GameWindow window) : IWindowLocator
{
    public GameWindow Find(string titleContains) => window;
}

internal sealed record PixelValueState(int Value) : LiveGameState;

internal sealed class PixelValueReader : IGameReader
{
    public LiveGameState Read(Frame frame, LiveGameState? previous, int? actionIndex) =>
        new PixelValueState(frame.Bgra[0]);

    public float GetReward(LiveGameState previous, LiveGameState current) =>
        ((PixelValueState)current).Value - ((PixelValueState)previous).Value;

    public bool IsTerminated(LiveGameState state) => false;
    public bool IsWin(LiveGameState state) => false;
    public float[] EncodeVector(LiveGameState state) => [((PixelValueState)state).Value];
    public PixelRect? GetVisualRegion(LiveGameState state) => new(0, 0, 1, 1);
    public int[] GetProbeState(LiveGameState state) => [((PixelValueState)state).Value];
    public bool IsCleanReset(LiveGameState state) => ((PixelValueState)state).Value == 0;
}
