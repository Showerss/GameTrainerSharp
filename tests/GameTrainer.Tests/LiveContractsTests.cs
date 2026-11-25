using GameTrainer.Core;
using GameTrainer.Live;

namespace GameTrainer.Tests;

public class LiveContractsTests
{
    [Fact]
    public void Capture_diagnostics_support_distinct_recovery_paths_and_preserve_causes()
    {
        var cause = new InvalidOperationException("Diagnostic cause");

        Assert.Equal(("retry", "Unreadable", cause),
            Recover(new UnreadableFrameException("Unreadable", cause)));
        Assert.Equal(("locate", "Board missing", cause),
            Recover(new BoardNotFoundException("Board missing", cause)));
        Assert.Equal(("retry", "No cause", (Exception?)null),
            Recover(new UnreadableFrameException("No cause")));
        Assert.Equal(("locate", "No cause", (Exception?)null),
            Recover(new BoardNotFoundException("No cause")));

        static (string Recovery, string Message, Exception? Cause) Recover(Exception failure)
        {
            try
            {
                throw failure;
            }
            catch (UnreadableFrameException exception)
            {
                return ("retry", exception.Message, exception.InnerException);
            }
            catch (BoardNotFoundException exception)
            {
                return ("locate", exception.Message, exception.InnerException);
            }
        }
    }

    [Fact]
    public void Deterministic_timing_accumulates_delays_without_sleeping_and_rejects_negative_delay()
    {
        ILiveTiming timing = new DeterministicLiveTiming();
        var start = timing.Elapsed;
        timing.Delay(TimeSpan.FromTicks(3));
        timing.Delay(TimeSpan.Zero);
        timing.Delay(TimeSpan.FromTicks(7));

        Assert.Equal(TimeSpan.FromTicks(10), timing.Elapsed - start);
        Assert.Throws<ArgumentOutOfRangeException>(() => timing.Delay(TimeSpan.FromTicks(-1)));
        Assert.Equal(TimeSpan.FromTicks(10), timing.Elapsed - start);
    }

    [Fact]
    public void Live_timing_advances_monotonically_during_positive_delay()
    {
        ILiveTiming timing = new LiveTiming();
        var start = timing.Elapsed;
        timing.Delay(TimeSpan.Zero);
        timing.Delay(TimeSpan.FromMilliseconds(20));
        var end = timing.Elapsed;

        Assert.True(end - start >= TimeSpan.FromMilliseconds(10));
        Assert.Throws<ArgumentOutOfRangeException>(() => timing.Delay(TimeSpan.FromTicks(-1)));
        Assert.True(timing.Elapsed >= end);
    }

    [Fact]
    public void Null_sender_never_forwards_input()
    {
        var recording = new RecordingInputSender();
        var window = new GameWindow(0, new PixelRect(0, 0, 1, 1));
        recording.Focus(window);
        recording.Tap(Key.W);
        recording.Chord(Key.Control, Key.O);
        Assert.Equal(3, recording.Sends.Count);
        recording.Sends.Clear();

        var frame = new Frame([1, 2, 3, 4], 1, 1, 4);
        var backend = new LiveBackend(new FixedWindowLocator(window), new FrozenCapture(frame),
            new NullInputSender());
        backend.Input.Focus(backend.WindowLocator.Find("Fake game"));
        backend.Input.Tap(Key.W);
        backend.Input.Chord(Key.Control, Key.O);

        Assert.Empty(recording.Sends);
        Assert.Same(frame, backend.Capture.Capture(window));
    }

    [Fact]
    public void Valid_profile_connects_reader_observations_to_core_shape_and_probe()
    {
        var profile = CreateProfile();
        var state = profile.Reader.Read(new Frame([7, 0, 0, 0], 1, 1, 4), null, null);

        var vector = profile.Reader.EncodeVector(state);
        Assert.Equal(profile.Spec.VectorObservationSize, vector.Length);
        Assert.Equal([7f], vector);
        Assert.Equal(profile.Probe!.ExpectedBefore,
            profile.Reader.GetProbeState(state)[profile.Probe.TargetIndex]);
        Assert.Equal(profile.Spec.ActionCount, profile.Actions.Count);
    }

    [Fact]
    public void Profile_accepts_visual_only_observation_shape()
    {
        var profile = CreateProfile(spec: new EnvironmentSpec(0, 1, 1, 1, 1, ["Move"]));
        var state = profile.Reader.Read(new Frame([7, 0, 0, 0], 1, 1, 4), null, null);

        Assert.Equal(new PixelRect(0, 0, profile.Spec.VisualWidth, profile.Spec.VisualHeight),
            profile.Reader.GetVisualRegion(state));
    }

    [Theory]
    [InlineData(-1, 1, 1, 1, 1, 1)]
    [InlineData(1, -1, 1, 1, 1, 1)]
    [InlineData(1, 1, 0, 1, 1, 1)]
    [InlineData(1, 1, 1, 0, 1, 1)]
    [InlineData(1, 1, 1, 1, 0, 0)]
    [InlineData(1, 1, 1, 1, 2, 2)]
    [InlineData(1, 1, 1, 1, 1, 0)]
    public void Profile_rejects_invalid_observation_shape_and_action_count(
        int vectorSize, int channels, int height, int width, int actionCount, int nameCount)
    {
        var spec = new EnvironmentSpec(vectorSize, channels, height, width, actionCount,
            Enumerable.Repeat("Move", nameCount).ToArray());

        Assert.ThrowsAny<ArgumentException>(() => CreateProfile(spec: spec));
    }

    [Theory]
    [InlineData(-1, 0, 1, 10)]
    [InlineData(0, -1, 1, 10)]
    [InlineData(0, 0, 0, 10)]
    [InlineData(0, 0, -1, 10)]
    [InlineData(0, 0, 1, 0)]
    [InlineData(0, 0, 1, -1)]
    public void Profile_rejects_negative_settling_and_nonpositive_timeout_or_step_cap(
        long actionTicks, long resetTicks, long timeoutTicks, int maxSteps)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateProfile(
            actionSettle: TimeSpan.FromTicks(actionTicks),
            resetSettle: TimeSpan.FromTicks(resetTicks),
            readTimeout: TimeSpan.FromTicks(timeoutTicks),
            maxSteps: maxSteps));
    }

    [Theory]
    [InlineData("WindowTitleContains")]
    [InlineData("Spec")]
    [InlineData("Actions")]
    [InlineData("Reset")]
    [InlineData("Reader")]
    public void Profile_rejects_missing_required_values(string missing)
    {
        var valid = CreateProfile();

        var exception = Assert.Throws<ArgumentNullException>(() => new LiveGameProfile(
            missing == "WindowTitleContains" ? null! : valid.WindowTitleContains,
            missing == "Spec" ? null! : valid.Spec,
            missing == "Actions" ? null! : valid.Actions,
            missing == "Reset" ? null! : valid.Reset,
            valid.ActionSettle, valid.ResetSettle, valid.ReadTimeout, valid.MaxSteps,
            missing == "Reader" ? null! : valid.Reader));

        Assert.Equal(missing, exception.ParamName);
    }

    [Fact]
    public void Profile_rejects_blank_window_title()
    {
        Assert.Throws<ArgumentException>(() => CreateProfile(title: " \t"));
    }

    [Theory]
    [InlineData("null-action-sequence", "Actions")]
    [InlineData("null-action-step", "Actions")]
    [InlineData("null-reset-step", "Reset")]
    [InlineData("negative-action-settle", "Actions")]
    [InlineData("negative-reset-settle", "Reset")]
    public void Profile_rejects_invalid_key_sequences(string invalid, string parameterName)
    {
        var valid = CreateProfile();
        IReadOnlyList<IReadOnlyList<KeyStep>> actions = invalid switch
        {
            "null-action-sequence" => [null!],
            "null-action-step" => [[null!]],
            "negative-action-settle" => [[new KeyStep(Key.W, SettleAfter: TimeSpan.FromTicks(-1))]],
            _ => valid.Actions
        };
        IReadOnlyList<KeyStep> reset = invalid switch
        {
            "null-reset-step" => [null!],
            "negative-reset-settle" => [new KeyStep(Key.O, SettleAfter: TimeSpan.FromTicks(-1))],
            _ => valid.Reset
        };

        var exception = Assert.ThrowsAny<ArgumentException>(() => CreateProfile(actions: actions, reset: reset));
        Assert.Equal(parameterName, exception.ParamName);
    }

    [Theory]
    [InlineData(0, 1, 4, 4, typeof(ArgumentOutOfRangeException))]
    [InlineData(-1, 1, 4, 4, typeof(ArgumentOutOfRangeException))]
    [InlineData(1, 0, 4, 4, typeof(ArgumentOutOfRangeException))]
    [InlineData(1, -1, 4, 4, typeof(ArgumentOutOfRangeException))]
    [InlineData(2, 1, 7, 8, typeof(ArgumentOutOfRangeException))]
    [InlineData(1, 1, -1, 4, typeof(ArgumentOutOfRangeException))]
    [InlineData(1, 2, 8, 15, typeof(ArgumentException))]
    [InlineData(int.MaxValue, 1, int.MaxValue, 4, typeof(OverflowException))]
    [InlineData(1, int.MaxValue, 4, 4, typeof(OverflowException))]
    public void Frame_validation_rejects_invalid_buffer_and_stride(
        int width, int height, int stride, int bufferLength, Type exceptionType)
    {
        Assert.Throws(exceptionType, () => new Frame(new byte[bufferLength], width, height, stride));
    }

    [Fact]
    public void Null_frame_buffer_and_frozen_source_are_rejected_at_construction()
    {
        Assert.Throws<ArgumentNullException>(() => new Frame(null!, 1, 1, 4));
        Assert.Throws<ArgumentNullException>(() => new FrozenCapture(null!));
    }

    [Fact]
    public void Frozen_capture_returns_stored_frame_without_source_buffer_reuse_mutating_it()
    {
        byte[] source = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        var expected = source.ToArray();
        var frame = new Frame(source, Width: 2, Height: 1, Stride: 12);
        var capture = new FrozenCapture(frame);
        Array.Fill(source, (byte)0);

        var first = capture.Capture(new GameWindow(0, new PixelRect(0, 0, 2, 1)));
        var second = capture.Capture(new GameWindow(0, new PixelRect(5, 6, 20, 10)));

        Assert.Same(frame, first);
        Assert.Same(first, second);
        Assert.Equal(expected, first.Bgra);
        Assert.Equal((2, 1, 12), (first.Width, first.Height, first.Stride));
    }

    private static LiveGameProfile CreateProfile(
        string title = "Fake game", EnvironmentSpec? spec = null,
        TimeSpan? actionSettle = null, TimeSpan? resetSettle = null,
        TimeSpan? readTimeout = null, int maxSteps = 10,
        IReadOnlyList<IReadOnlyList<KeyStep>>? actions = null,
        IReadOnlyList<KeyStep>? reset = null) => new(
        WindowTitleContains: title,
        Spec: spec ?? new EnvironmentSpec(1, 1, 1, 1, 1, ["Move"]),
        Actions: actions ?? [[new KeyStep(Key.W, Key.Control, TimeSpan.Zero)]],
        Reset: reset ?? [new KeyStep(Key.O)],
        ActionSettle: actionSettle ?? TimeSpan.Zero,
        ResetSettle: resetSettle ?? TimeSpan.Zero,
        ReadTimeout: readTimeout ?? TimeSpan.FromSeconds(1),
        MaxSteps: maxSteps,
        Reader: new PixelValueReader(),
        Probe: new LiveProbe([0], 0, 7, 8));
}
