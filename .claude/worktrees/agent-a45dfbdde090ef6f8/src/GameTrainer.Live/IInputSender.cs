namespace GameTrainer.Live;

public interface IInputSender
{
    void Focus(GameWindow window);
    void Tap(Key key);
    void Chord(Key modifier, Key key);
}
