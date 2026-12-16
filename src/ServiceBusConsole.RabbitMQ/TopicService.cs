using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>Exchanges as topics, and the queues bound to each as its subscriptions, with their binding keys.</summary>
internal sealed class TopicService(Topology topology, string vhost, ILogger<TopicService> logger) : ITopicService
{
    public async IAsyncEnumerable<TopicInfo> GetTopicsAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        logger.LogInformation("Listing exchanges of {Vhost}", vhost);
        var routing = await topology.GetRoutingAsync(ct);
        var bound = routing.QueueBindings.ToLookup(b => b.Source);
        foreach (var exchange in routing.Topics)
            yield return new TopicInfo
            {
                Name = exchange.Name,
                SubscriptionCount = bound[exchange.Name].Select(b => b.Destination).Distinct().Count(),
                Properties = RabbitMqProperties.Of(exchange),
            };
    }

    public IAsyncEnumerable<SubscriptionInfo> GetSubscriptionsAsync(string topicName, CancellationToken ct = default) =>
        SubscriptionsAsync(topicName, ct);

    public IAsyncEnumerable<SubscriptionInfo> GetAllSubscriptionsAsync(CancellationToken ct = default) => SubscriptionsAsync(null, ct);

    // Bindings name no other exchange to forward to: exchange-to-exchange bindings are not subscriptions.
    public IAsyncEnumerable<SubscriptionForwarding> GetForwardingAsync(CancellationToken ct = default) => AsyncEnumerable.Empty<SubscriptionForwarding>();

    private async IAsyncEnumerable<SubscriptionInfo> SubscriptionsAsync(string? topicName, [EnumeratorCancellation] CancellationToken ct)
    {
        logger.LogInformation("Listing bindings of {Exchange} in {Vhost}", topicName ?? "every exchange", vhost);
        var routing = await topology.GetRoutingAsync(ct);
        var topics = routing.Topics.Select(e => e.Name).Where(name => topicName is null || name == topicName).ToHashSet();
        var queues = routing.Queues.ToDictionary(q => q.Name);
        var subscriptions = routing.QueueBindings
            .Where(b => topics.Contains(b.Source) && queues.ContainsKey(b.Destination))
            .GroupBy(b => (Exchange: b.Source, Queue: b.Destination));
        foreach (var subscription in subscriptions)
        {
            var queue = queues[subscription.Key.Queue];
            yield return new SubscriptionInfo
            {
                Name = queue.Name,
                TopicName = subscription.Key.Exchange,
                ActiveMessageCount = queue.Messages,
                DeadLetterMessageCount = routing.Routes.DeadLetterQueueOf(queue.Name) is { } dlq && queues.TryGetValue(dlq, out var deadLetters) ? deadLetters.Messages : 0,
                Properties = RabbitMqProperties.Of(subscription),
            };
        }
    }
}
