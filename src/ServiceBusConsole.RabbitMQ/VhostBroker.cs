namespace ServiceBusConsole.RabbitMQ;

/// <summary>
/// A virtual host: queues and their messages. A peek takes messages and puts them back (<see cref="PeekKind.Requeues"/>), except from a stream;
/// a queue's dead letters are in the queue its dead-letter exchange routes to; queues can be deleted; a stream is peeked
/// from an offset; metrics come from the management API's samples. Exchanges are its topics, the queues bound to one its subscriptions.
/// </summary>
internal sealed class VhostBroker(
    BrokerInfo info, AmqpConnection amqp, IQueueService queues, ITopicService topics, MessageService messages, IDeletionService deletion, IMetricsService metrics)
    : IBroker, IHasPeek, IHasSeek, IHasDeadLetters, IHasDeletion, IHasMetrics, IHasTopics
{
    public ITopicService Topics => topics;

    public IMetricsService Metrics => metrics;

    public ISeekService Seek => messages;

    public IDeletionService Deletion => deletion;

    public IDeadLetterService DeadLetters => messages;

    public BrokerInfo Info => info;
    public IQueueService Queues => queues;
    public IMessageService Messages => messages;
    public IPeekService Peek => messages;

    public ValueTask DisposeAsync() => amqp.DisposeAsync();
}
