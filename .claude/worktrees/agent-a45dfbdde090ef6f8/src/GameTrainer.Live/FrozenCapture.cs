namespace GameTrainer.Live;

public sealed class FrozenCapture : IScreenCapture
{
    private readonly Frame _frame;

    public FrozenCapture(Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        _frame = frame;
    }

    public Frame Capture(GameWindow window) => _frame;
}
