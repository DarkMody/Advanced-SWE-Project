using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Api.BillerIntegration.Gateway;

public interface IBillerAdapterFactory
{
    /// <exception cref="UnknownBillerException">No adapter serves this biller code.</exception>
    IBillerAdapter Create(string billerCode);
}

/// <summary>Finds the adapter for a biller code. Adapters are discovered through dependency injection, so a new biller adds no code here.</summary>
public sealed class BillerAdapterFactory : IBillerAdapterFactory
{
    private readonly IReadOnlyDictionary<string, IBillerAdapter> _adapters;

    public BillerAdapterFactory(IEnumerable<IBillerAdapter> adapters)
    {
        var map = new Dictionary<string, IBillerAdapter>(StringComparer.OrdinalIgnoreCase);
        foreach (var adapter in adapters)
        {
            if (!map.TryAdd(adapter.BillerCode, adapter))
                throw new InvalidOperationException($"Two adapters claim biller code '{adapter.BillerCode}'.");
        }

        _adapters = map;
    }

    public IBillerAdapter Create(string billerCode) =>
        _adapters.TryGetValue(billerCode, out var adapter) ? adapter : throw new UnknownBillerException(billerCode);
}
