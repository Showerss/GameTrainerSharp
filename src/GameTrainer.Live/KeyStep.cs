namespace GameTrainer.Live;

public sealed record KeyStep(Key Key, Key? Modifier = null, TimeSpan? SettleAfter = null);
