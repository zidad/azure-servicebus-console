using System.Runtime.CompilerServices;
using Azure.Core;
using Azure.ResourceManager;
using Azure.ResourceManager.Monitor;
using Microsoft.Extensions.Logging;
using ServiceBusConsole.AzureServiceBus.Resources;

namespace ServiceBusConsole.AzureServiceBus;

internal sealed class MetricsService(BrokerInfo ns, ArmClient armClient, ILogger<MetricsService> logger) : IMetricsService
{
    // Azure Monitor keeps platform metrics for 93 days.
    private static readonly MetricsRetention Retention = new(TimeSpan.FromDays(93), TimeSpan.FromDays(93));

    public Task<MetricsRetention> GetRetentionAsync(CancellationToken ct = default) => Task.FromResult(Retention);

    public async IAsyncEnumerable<MessageMetrics> GetMetricsAsync(MetricsScope scope, MetricsWindow window, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var resource = new ResourceIdentifier(ns.Property(NamespaceProperties.ResourceId)
            ?? throw new InvalidOperationException(Strings.MetricsService_NoResourceId));

        logger.LogInformation("Loading metrics of {Scope} in {Namespace}", scope, ns.Name);
        var results = await Task.WhenAll(MonitorMetrics.Queries(scope, window)
            .Select(query => armClient.GetMonitorMetricsAsync(resource, query, ct).ToListAsync(ct).AsTask()));

        var metrics = results.SelectMany(r => r).ToList();
        if (metrics.FirstOrDefault(m => m.ErrorCode is { } code && code != "Success") is { } failed)
            throw new InvalidOperationException(failed.ErrorMessage ?? failed.ErrorCode);
        yield return MonitorMetrics.ToMessageMetrics(window, metrics);
    }

    public async IAsyncEnumerable<EntityTraffic> GetIncomingByEntityAsync(MetricsWindow window, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var resource = new ResourceIdentifier(ns.Property(NamespaceProperties.ResourceId)
            ?? throw new InvalidOperationException(Strings.MetricsService_NoResourceId));

        logger.LogInformation("Loading incoming messages per entity in {Namespace}", ns.Name);
        var metrics = await armClient.GetMonitorMetricsAsync(resource, MonitorMetrics.IncomingByEntity(window), ct).ToListAsync(ct);
        if (metrics.FirstOrDefault(m => m.ErrorCode is { } code && code != "Success") is { } failed)
            throw new InvalidOperationException(failed.ErrorMessage ?? failed.ErrorCode);
        yield return MonitorMetrics.ToEntityTraffic(window, metrics);
    }
}
