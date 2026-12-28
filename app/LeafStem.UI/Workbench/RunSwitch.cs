namespace LeafStem.UI.Workbench;

/// <summary>S6.72 (K2 A): the one switch 允許執行程式, shared with Leaf Chat's 允許執行命令 (the shell keeps them the same).
/// Only the person turns it on, from a question the 工作台 shows; the model never sends anything to the 終端機.</summary>
public sealed class RunSwitch
{
    private readonly Func<bool> _allowed;
    private readonly Func<bool, Task<bool>> _set;

    /// <param name="allowed">Whether programs may run now.</param>
    /// <param name="set">Turns it on or off; true when it was saved.</param>
    public RunSwitch(Func<bool> allowed, Func<bool, Task<bool>> set) => (_allowed, _set) = (allowed, set);

    public bool Allowed => _allowed();

    /// <summary>It was turned on or off (here, in Leaf Chat or in 設定): to what.</summary>
    public event Action<bool>? Changed;

    public Task<bool> Set(bool on) => _set(on);

    /// <summary>The shell says that the switch changed, and to what.</summary>
    public void Raise(bool on) => Changed?.Invoke(on);
}
