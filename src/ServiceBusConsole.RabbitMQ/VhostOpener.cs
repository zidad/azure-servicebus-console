using EasyNetQ.Management.Client;
using Microsoft.Extensions.Logging;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>Opens a virtual host (<see cref="BrokerInfo.Name"/>), with services wrapped by the registered decorators.</summary>
internal sealed class VhostOpener(
    RabbitMqOptions options, IManagementClient management, ILoggerFactory loggers, IEnumerable<IBrokerDecorator> decorators) : IBrokerOpener
{
    public IBroker Open(BrokerInfo info)
    {
        loggers.CreateLogger<VhostOpener>().LogInformation("Opening virtual host {Vhost} on {Server}", info.Name, options.Management);
        var amqp = new AmqpConnection(options, info.Name);
        var topology = new Topology(management, options, info.Name);
        IQueueService queues = new QueueService(topology, info.Name, loggers.CreateLogger<QueueService>());
        ITopicService topics = new TopicService(topology, info.Name, loggers.CreateLogger<TopicService>());
        return new VhostBroker(
            info,
            amqp,
            decorators.Aggregate(queues, (service, decorator) => decorator.Decorate(info, service)),
            decorators.Aggregate(topics, (service, decorator) => decorator.Decorate(info, service)),
            new MessageService(amqp, management, options, topology, loggers.CreateLogger<MessageService>()),
            decorators.Aggregate<IBrokerDecorator, IDeletionService>(
                new DeletionService(management, options, info.Name, loggers.CreateLogger<DeletionService>()),
                (service, decorator) => decorator.Decorate(info, service)),
            decorators.Aggregate<IBrokerDecorator, IMetricsService>(
                new MetricsService(management, options, topology, info.Name, loggers.CreateLogger<MetricsService>()),
                (service, decorator) => decorator.Decorate(info, service)));
    }
}
