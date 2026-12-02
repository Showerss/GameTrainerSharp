using System.Diagnostics;

namespace GameTrainer.Live;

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
