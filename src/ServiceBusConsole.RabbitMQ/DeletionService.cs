using EasyNetQ.Management.Client;
using Microsoft.Extensions.Logging;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>
/// Deletes queues and exchanges through the management API; deleting a subscription unbinds its queue from the exchange and
/// keeps the queue. A deleted queue's dead-letter queue stays, as a queue of its own.
/// </summary>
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

    public async Task DeleteTopicAsync(string topicName, CancellationToken ct = default)
    {
        logger.LogWarning("Deleting exchange {Exchange} of {Vhost}", topicName, vhost);
        try
        {
            await RabbitMqErrors.Management(options, async () =>
            {
                await management.DeleteExchangeAsync(vhost, topicName, cancellationToken: ct);
                return true;
            });
        }
        catch (Exception e) when (RabbitMqErrors.IsNotFound(e))
        {
            throw new InvalidOperationException(Strings.FormatMessageService_NoExchange(topicName, vhost), e);
        }
    }

    public async Task DeleteSubscriptionAsync(string topicName, string subscriptionName, CancellationToken ct = default)
    {
        logger.LogWarning("Unbinding queue {Queue} from exchange {Exchange} of {Vhost}", subscriptionName, topicName, vhost);
        var bindings = await RabbitMqErrors.Management(options, () => management.GetQueueBindingsAsync(vhost, topicName, subscriptionName, ct));
        foreach (var binding in bindings.Where(b => b.PropertiesKey is not null))
            await RabbitMqErrors.Management(options, async () =>
            {
                await management.DeleteQueueBindingAsync(vhost, topicName, subscriptionName, binding.PropertiesKey ?? "", ct);
                return true;
            });
    }
}
