namespace ServiceBusConsole.Abstractions;

/// <summary>Metrics of a broker: Azure Monitor for Service Bus, the management API's samples for RabbitMQ.</summary>
public interface IMetricsService
{
    /// <summary>Throughput and backlog of <paramref name="scope"/> over <paramref name="window"/>, intervals without data as 0.</summary>
    IAsyncEnumerable<MessageMetrics> GetMetricsAsync(MetricsScope scope, MetricsWindow window, CancellationToken ct = default);

    /// <summary>Incoming messages of every queue and topic over <paramref name="window"/>, in one request.</summary>
    IAsyncEnumerable<EntityTraffic> GetIncomingByEntityAsync(MetricsWindow window, CancellationToken ct = default);

    /// <summary>How far back the broker keeps metrics; windows longer than that have no data before it.</summary>
    Task<MetricsRetention> GetRetentionAsync(CancellationToken ct = default);
}
