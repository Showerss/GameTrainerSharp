using GameTrainer.Core;
using GameTrainer.Core.Diagnostics;
using GameTrainer.Live;

namespace GameTrainer.Tests;

/// <summary>Shared fake backend and assertions for the live environment test classes.</summary>
internal static class LiveWindowEnvironmentTestKit
{
    internal static void Operate(Rig rig, bool step)
    {
        if (step) rig.Environment.Step(0);
        else rig.Environment.Reset();
    }

    internal static void AssertUnavailable(Rig rig)
    {
        AssertResetRequired(() => _ = rig.Environment.CurrentState);
        AssertResetRequired(() => _ = rig.Environment.CurrentFrame);
        AssertResetRequired(() => _ = rig.Environment.IsWin);
        AssertResetRequired(() => rig.Environment.GetVectorObservation());
        AssertResetRequired(() => rig.Environment.GetVisualObservation());
        var count = rig.Events.Count;
        AssertResetRequired(() => rig.Environment.Step(0));
        Assert.Equal(count, rig.Events.Count);
    }

    internal static void AssertResetRequired(Action action) =>
        Assert.Contains("reset", Assert.Throws<InvalidOperationException>(action).Message, StringComparison.OrdinalIgnoreCase);

    internal static Frame Pixel(byte value) => new([value, 0, value, 255], 1, 1, 4);
    internal sealed record State(int Value, int Cursor) : LiveGameState;

    internal sealed class Rig : IWindowLocator, IScreenCapture, IInputSender, ILiveTiming, IGameReader
    {
        private TimeSpan _elapsed;
        private int _windowNumber;
        public List<string> Events { get; } = [];
        public List<Frame> Captured { get; } = [];
        public List<(LiveGameState? Previous, int? Action)> Reads { get; } = [];
        public Queue<Frame> Frames { get; } = [];
        public Queue<Exception> ReadFailures { get; } = [];
        public string? FailureStage { get; set; }
        public Exception? PersistentReadFailure { get; set; }
        public Exception? CaptureFailure { get; set; }
        public Exception? RetryDelayFailure { get; set; }
        public int CaptureCostMs { get; set; }
        public int ReadCostMs { get; set; }
        public int ElapsedReads { get; private set; }
        public int Board { get; private set; }
        public int EncoderCalls { get; private set; }
        public int RegionCalls { get; private set; }
        public int TerminalAt { get; set; } = int.MaxValue;
        public bool Win { get; set; }
        public LiveBackend Backend { get; }
        public LiveGameProfile Profile { get; }
        public LiveWindowEnvironment Environment { get; }

        public Rig(int vectorSize = 2, int maxSteps = 10, int timeoutMs = 125)
        {
            Backend = new(this, this, this);
            Profile = new("Fake game", new EnvironmentSpec(vectorSize, 3, 1, 1, 6,
                    ["Up", "Down", "Left", "Right", "Open", "Flag"]),
                [[new(Key.W, SettleAfter: TimeSpan.FromMilliseconds(5))], [new(Key.S)],
                    [new(Key.A)], [new(Key.D)], [new(Key.O)],
                    [new(Key.P, Key.Control, TimeSpan.FromMilliseconds(5))]],
                [new(Key.O, Key.Control, TimeSpan.FromMilliseconds(10)), new(Key.P)],
                TimeSpan.FromMilliseconds(15), TimeSpan.FromMilliseconds(20),
                TimeSpan.FromMilliseconds(timeoutMs), maxSteps, this);
            Environment = new(Profile, Backend, this);
        }

        public TimeSpan Elapsed
        {
            get
            {
                ElapsedReads++;
                return _elapsed;
            }
        }
        private void Fail(string stage)
        {
            if (FailureStage == stage)
                throw new InvalidOperationException(stage == "find" ? "Window 'Fake game' missing" : $"{stage} failed");
        }
        public GameWindow Find(string titleContains)
        {
            Events.Add($"find:{titleContains}");
            Fail("find");
            return new(++_windowNumber, new(0, 0, 1, 1));
        }
        public void Focus(GameWindow window)
        {
            Events.Add($"focus:{window.Handle}");
            Fail("focus");
        }
        public void Tap(Key key)
        {
            Events.Add($"tap:{key}");
            Fail("tap");
            if (key == Key.W) Board += 7;
        }
        public void Chord(Key modifier, Key key)
        {
            Events.Add($"chord:{modifier}:{key}");
            Fail("tap");
            if (key == Key.O) Board = 0;
            if (key == Key.P) Board += 7;
        }
        public void Delay(TimeSpan duration)
        {
            Events.Add($"delay:{duration.TotalMilliseconds}");
            Fail("delay");
            if (duration == TimeSpan.FromMilliseconds(50) && RetryDelayFailure is not null)
                throw RetryDelayFailure;
            _elapsed += duration;
        }
        public Frame Capture(GameWindow window)
        {
            Events.Add($"capture:{_elapsed.TotalMilliseconds}");
            Fail("capture");
            if (CaptureFailure is not null) throw CaptureFailure;
            _elapsed += TimeSpan.FromMilliseconds(CaptureCostMs);
            var frame = Frames.Count > 0 ? Frames.Dequeue() : Pixel((byte)Board);
            Captured.Add(frame);
            return frame;
        }
        public LiveGameState Read(Frame frame, LiveGameState? previous, int? actionIndex)
        {
            Events.Add("read");
            Reads.Add((previous, actionIndex));
            _elapsed += TimeSpan.FromMilliseconds(ReadCostMs);
            Fail("read");
            if (ReadFailures.Count > 0) throw ReadFailures.Dequeue();
            if (PersistentReadFailure is not null) throw PersistentReadFailure;
            return new State(frame.Bgra[0], previous is State state ? state.Cursor + 1 : 0);
        }
        public float GetReward(LiveGameState previous, LiveGameState current)
        {
            Fail("reward");
            return ((State)current).Value - ((State)previous).Value;
        }
        public bool IsTerminated(LiveGameState state)
        {
            Fail("terminal");
            return ((State)state).Value >= TerminalAt;
        }
        public bool IsWin(LiveGameState state)
        {
            Fail("win");
            return Win && ((State)state).Value >= TerminalAt;
        }
        public float[] EncodeVector(LiveGameState state)
        {
            EncoderCalls++;
            return [((State)state).Value, ((State)state).Cursor];
        }
        public PixelRect? GetVisualRegion(LiveGameState state)
        {
            RegionCalls++;
            return new(0, 0, 1, 1);
        }
        public int[] GetProbeState(LiveGameState state) => [((State)state).Value];
        public bool IsCleanReset(LiveGameState state) => ((State)state).Value == 0;
    }
}
