namespace ServiceBusConsole.Abstractions;

/// <summary>Incoming messages per interval of every queue and topic of a namespace over a <see cref="MetricsWindow"/>.</summary>
public sealed record EntityTraffic
{
    public required MetricsWindow Window { get; init; }

    /// <summary>By entity name; entities without any traffic may be missing.</summary>
    public required IReadOnlyDictionary<string, IReadOnlyList<MetricPoint>> Incoming { get; init; }

    /// <summary>From the cache, while the live traffic is still on its way.</summary>
    public bool IsRefreshing { get; init; }

    /// <summary>Topics by name where the broker names them apart from queues (RabbitMQ's exchanges); null where <see cref="Incoming"/> holds topics too.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<MetricPoint>>? Topics { get; set; }

    /// <summary>The entity's points, matched ignoring case (Azure Monitor lower-cases names); none when unknown.</summary>
    public IReadOnlyList<MetricPoint> Of(string entity, EntityKind kind = EntityKind.Queue) =>
        (kind, Topics) switch
        {
            (EntityKind.Topic, { } topics) => Lookup(topics, entity),
            _ => Lookup(Incoming, entity),
        };

    private static IReadOnlyList<MetricPoint> Lookup(IReadOnlyDictionary<string, IReadOnlyList<MetricPoint>> byName, string entity) =>
        byName.TryGetValue(entity, out var points) ? points
        : byName.FirstOrDefault(e => string.Equals(e.Key, entity, StringComparison.OrdinalIgnoreCase)).Value ?? [];
}
