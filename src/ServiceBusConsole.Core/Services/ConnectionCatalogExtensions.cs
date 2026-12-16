namespace ServiceBusConsole.Core.Services;

public static class ConnectionCatalogExtensions
{
    /// <summary>
    /// The known connections (the emulator), then the listed ones by name (the signed-in account's subscriptions).
    /// Yields the whole list each time it grows (cached entries first, then live ones).
    /// </summary>
    public static async IAsyncEnumerable<IReadOnlyList<ConnectionInfo>> ListConnectionsAsync(
        this IConnectionCatalog service,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var known = service.KnownConnections;
        var byId = new Dictionary<string, ConnectionInfo>();
        yield return known;
        await foreach (var sub in service.GetConnectionsAsync(ct))
        {
            if (sub.Id is null || known.Any(k => k.Id == sub.Id)) continue;
            byId[sub.Id] = sub;
            yield return [.. known, .. byId.Values.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
    }

    /// <summary>Namespaces of <paramref name="subscription"/>: cached first, then live.</summary>
    public static IAsyncEnumerable<BrokerInfo> GetBrokersAsync(
        this IConnectionCatalog service, ConnectionInfo subscription, CancellationToken ct = default) =>
        subscription.Id is { } id
            ? service.GetBrokersAsync(id, ct)
            : new[] { BrokerInfo.Emulator }.ToAsyncEnumerable();
}
