using ElectroCo.Mock.Models;
namespace ElectroCo.Mock.Services;
public sealed class MockSettingsHolder(MockSettings initial)
{
    private readonly object _gate=new(); private MockSettings _current=initial;
    public MockSettings Current { get { lock(_gate) return _current; } }
    public void Set(MockSettings settings) { lock(_gate) _current=settings; }
}
