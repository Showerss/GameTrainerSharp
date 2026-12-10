using System.Diagnostics;

namespace GameTrainer.Live;

/// <summary>
/// Real-time <see cref="ILiveTiming"/>. Blocking is intentional: the synchronous live environment
/// runs on the training/runner thread, never the GUI thread, and tests inject a deterministic clock.
/// </summary>
public sealed class LiveTiming : ILiveTiming
{
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

    public TimeSpan Elapsed => _stopwatch.Elapsed;

    public void Delay(TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
        Thread.Sleep(duration);
    }
}
