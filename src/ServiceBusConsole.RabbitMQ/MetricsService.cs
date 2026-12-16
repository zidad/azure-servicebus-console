using System.Runtime.CompilerServices;
using System.Text.Json;
using EasyNetQ.Management.Client;
using EasyNetQ.Management.Client.Model;
using Microsoft.Extensions.Logging;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>
/// Throughput and backlog from the management API's samples, kept as long as the server's retention policies say: by
/// default a day for the virtual host, an hour for each queue.
/// </summary>
internal sealed class MetricsService(IManagementClient management, RabbitMqOptions options, Topology topology, string vhost, ILogger<MetricsService> logger)
    : IMetricsService
{
    private const int PageSize = 100;

    // RabbitMQ's defaults, for a server that doesn't say.
    private static readonly MetricsRetention DefaultRetention = new(TimeSpan.FromDays(1), TimeSpan.FromHours(1));

    private readonly Lazy<Task<MetricsRetention>> _retention = new(() => LoadRetentionAsync(management, options));

    public Task<MetricsRetention> GetRetentionAsync(CancellationToken ct = default) => _retention.Value.WaitAsync(ct);

    public async IAsyncEnumerable<MessageMetrics> GetMetricsAsync(MetricsScope scope, MetricsWindow window, [EnumeratorCancellation] CancellationToken ct = default)
    {
        logger.LogInformation("Loading metrics of {Scope} in {Vhost}", scope, vhost);
        var (lengths, rates) = Criteria(window);
        yield return await scope.Match(
            async _ =>
            {
                var stats = await RabbitMqErrors.Management(options, () => management.GetVhostAsync(vhost, lengths, rates, ct));
                return Metrics(window, stats.MessageStats, stats.MessagesReadyDetails, deadLetters: null);
            },
            async entity => entity.Kind is EntityKind.Topic ? await ExchangeMetricsAsync(entity.Name, window, rates, ct) : await QueueMetricsAsync(entity.Name, window, lengths, rates, ct));
    }

    // An exchange keeps no messages: what came in and what it routed on.
    private async Task<MessageMetrics> ExchangeMetricsAsync(string name, MetricsWindow window, RatesCriteria rates, CancellationToken ct)
    {
        var exchange = await RabbitMqErrors.Management(options, () => management.GetExchangeAsync(vhost, name, rates, ct));
        return new()
        {
            Window = window,
            Incoming = ManagementSamples.Counts(exchange.MessageStats?.PublishInDetails?.Samples, window),
            Outgoing = ManagementSamples.Counts(exchange.MessageStats?.PublishOutDetails?.Samples, window),
            Active = ManagementSamples.Lengths(null, window),
            DeadLettered = ManagementSamples.Lengths(null, window),
        };
    }

    private async Task<MessageMetrics> QueueMetricsAsync(string name, MetricsWindow window, LengthsCriteria lengths, RatesCriteria rates, CancellationToken ct)
    {
        var queue = await RabbitMqErrors.Management(options, () => management.GetQueueAsync(vhost, name, lengths, rates, ct));
        var deadLetters = Topology.HasDeadLetterExchange(queue) && (await topology.GetAsync(ct)).Routes.DeadLetterQueueOf(queue.Name) is { } dlq
            ? (await RabbitMqErrors.Management(options, () => management.GetQueueAsync(vhost, dlq, lengths, cancellationToken: ct))).MessagesReadyDetails
            : null;
        return Metrics(window, queue.MessageStats, queue.MessagesReadyDetails, deadLetters);
    }

    public async IAsyncEnumerable<EntityTraffic> GetIncomingByEntityAsync(MetricsWindow window, [EnumeratorCancellation] CancellationToken ct = default)
    {
        logger.LogInformation("Loading incoming messages per queue in {Vhost}", vhost);
        var (_, rates) = Criteria(window);
        var incoming = new Dictionary<string, IReadOnlyList<MetricPoint>>();
        for (var page = 1; ; page++)
        {
            var criteria = new PageCriteria(page, PageSize);
            var result = await RabbitMqErrors.Management(options, () => management.GetQueuesByPageAsync(vhost, criteria, ratesCriteria: rates, cancellationToken: ct));
            foreach (var queue in result.Items)
                incoming[queue.Name] = ManagementSamples.Counts(queue.MessageStats?.PublishDetails?.Samples, window);
            if (page >= result.PageCount) break;
        }
        // Exchanges are named apart from queues; their listing takes no sample criteria, so their sparklines stay empty.
        yield return new EntityTraffic { Window = window, Incoming = incoming, Topics = new Dictionary<string, IReadOnlyList<MetricPoint>>() };
    }

    private static (LengthsCriteria Lengths, RatesCriteria Rates) Criteria(MetricsWindow window)
    {
        var age = (int)(window.To - window.From).TotalSeconds;
        var increment = (int)window.Interval.TotalSeconds;
        return (new LengthsCriteria(age, increment), new RatesCriteria(age, increment));
    }

    private static MessageMetrics Metrics(MetricsWindow window, MessageStats? stats, LengthsDetails? ready, LengthsDetails? deadLetters) => new()
    {
        Window = window,
        Incoming = ManagementSamples.Counts(stats?.PublishDetails?.Samples, window),
        Outgoing = ManagementSamples.Counts(stats?.DeliverGetDetails?.Samples, window),
        Active = ManagementSamples.Lengths(ready?.Samples, window),
        DeadLettered = ManagementSamples.Lengths(deadLetters?.Samples, window),
    };

    // sample_retention_policies: ages in seconds per kind, "global" for the virtual hosts, "basic" for queues.
    private static async Task<MetricsRetention> LoadRetentionAsync(IManagementClient management, RabbitMqOptions options)
    {
        var overview = await RabbitMqErrors.Management(options, () => management.GetOverviewAsync());
        if (overview.JsonExtensionData?.TryGetValue("sample_retention_policies", out var policies) != true || policies.ValueKind != JsonValueKind.Object)
            return DefaultRetention;
        return new(Longest(policies, "global") ?? DefaultRetention.Broker, Longest(policies, "basic") ?? DefaultRetention.Entity);
    }

    private static TimeSpan? Longest(JsonElement policies, string kind) =>
        policies.TryGetProperty(kind, out var ages) && ages.ValueKind == JsonValueKind.Array && ages.GetArrayLength() > 0
            ? TimeSpan.FromSeconds(ages.EnumerateArray().Max(a => a.GetInt64()))
            : null;
}
