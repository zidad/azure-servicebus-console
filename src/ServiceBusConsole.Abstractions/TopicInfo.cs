namespace ServiceBusConsole.Abstractions;

public sealed record TopicInfo
{
    public required string Name { get; init; }
    public int SubscriptionCount { get; init; }

    /// <summary>The transport's own fields, in column order; a set accessor, so JSON without them reads as none.</summary>
    public IReadOnlyList<EntityProperty> Properties { get; set; } = [];
    public long ScheduledMessageCount { get; init; }

    /// <summary>From the cache, while the live listing is still on its way.</summary>
    public bool IsRefreshing { get; init; }
}
