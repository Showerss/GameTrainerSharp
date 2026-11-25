namespace GameTrainer.Live;

public sealed class NullInputSender : IInputSender
{
    public void Focus(GameWindow window) { }
    public void Tap(Key key) { }
    public void Chord(Key modifier, Key key) { }
}
