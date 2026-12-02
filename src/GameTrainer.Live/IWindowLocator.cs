namespace GameTrainer.Live;

public interface IWindowLocator
{
    GameWindow Find(string titleContains);
}
