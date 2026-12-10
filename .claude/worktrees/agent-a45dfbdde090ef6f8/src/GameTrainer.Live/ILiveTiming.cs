namespace GameTrainer.Live;

public interface ILiveTiming
{
    TimeSpan Elapsed { get; }
    void Delay(TimeSpan duration);
}
