using AquaCo.Mock.Models;

namespace AquaCo.Mock.Services;

public sealed class AquaSettingsHolder(AquaSettings initial)
{
    private readonly object _gate = new();
    private AquaSettings _current = initial;

    public AquaSettings Current
    {
        get { lock (_gate) return _current; }
    }

    public void Set(AquaSettings settings)
    {
        lock (_gate) _current = settings;
    }
}
