namespace GameTrainer.Live;

public sealed record LiveProbe(
    IReadOnlyList<int> Actions, int TargetIndex, int ExpectedBefore, int ExpectedAfter);
