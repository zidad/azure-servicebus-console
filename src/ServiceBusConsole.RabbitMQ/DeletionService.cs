using EasyNetQ.Management.Client;
using Microsoft.Extensions.Logging;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>Deletes queues through the management API. A deleted queue's dead-letter queue stays, as a queue of its own.</summary>
internal sealed class DeletionService(IManagementClient management, RabbitMqOptions options, string vhost, ILogger<DeletionService> logger) : IDeletionService
{
    public async Task DeleteQueueAsync(string queueName, CancellationToken ct = default)
    {
        logger.LogWarning("Deleting queue {Queue} of {Vhost}", queueName, vhost);
        try
        {
            await RabbitMqErrors.Management(options, async () =>
            {
                await management.DeleteQueueAsync(vhost, queueName, cancellationToken: ct);
                return true;
            });
        }
        catch (Exception e) when (RabbitMqErrors.IsNotFound(e))
        {
            throw new InvalidOperationException(Strings.FormatMessageService_NoQueue(queueName, vhost), e);
        }
    }

    // A virtual host has no topics: the UI offers these only on a broker with them.
    public Task DeleteTopicAsync(string topicName, CancellationToken ct = default) =>
        throw new InvalidOperationException(Strings.FormatMessageService_NotAQueue(topicName));

    public Task DeleteSubscriptionAsync(string topicName, string subscriptionName, CancellationToken ct = default) =>
        throw new InvalidOperationException(Strings.FormatMessageService_NotAQueue($"{topicName}/{subscriptionName}"));
}
