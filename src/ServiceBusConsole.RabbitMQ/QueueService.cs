using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>Queues of a virtual host with their counts; a queue's own dead-letter queue is its dead-letter count, not a row.</summary>
internal sealed class QueueService(Topology topology, string vhost, ILogger<QueueService> logger) : IQueueService
{
    public async IAsyncEnumerable<QueueInfo> GetQueuesAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        logger.LogInformation("Listing queues of {Vhost}", vhost);
        var (queues, routes) = await topology.GetAsync(ct);
        var counts = queues.ToDictionary(q => q.Name, q => q.Messages);
        foreach (var queue in queues.Where(q => !routes.IsDeadLetterQueue(q.Name)))
            yield return new QueueInfo
            {
                Name = queue.Name,
                ActiveMessageCount = queue.Messages,
                DeadLetterMessageCount = routes.DeadLetterQueueOf(queue.Name) is { } deadLetters ? counts.GetValueOrDefault(deadLetters) : 0,
                Properties = RabbitMqProperties.Of(queue),
            };
    }
}
