using TopUpNet.Mock.Models;

namespace TopUpNet.Mock.Services;

public sealed class TopUpSettingsHolder(TopUpSettings initial)
{
    private readonly object _gate = new();
    private TopUpSettings _current = initial;
    public TopUpSettings Current { get { lock (_gate) return _current; } }
    public void Set(TopUpSettings settings) { lock (_gate) _current = settings; }
}
