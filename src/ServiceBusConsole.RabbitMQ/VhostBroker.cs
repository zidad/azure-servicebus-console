namespace ServiceBusConsole.RabbitMQ;

/// <summary>
/// A virtual host: queues and their messages. A peek takes messages and puts them back (<see cref="PeekKind.Requeues"/>);
/// a queue's dead letters are in the queue its dead-letter exchange routes to; queues can be deleted; a stream is peeked
/// from an offset. No topics or metrics yet.
/// </summary>
internal sealed class VhostBroker(BrokerInfo info, AmqpConnection amqp, IQueueService queues, MessageService messages, IDeletionService deletion)
    : IBroker, IHasPeek, IHasSeek, IHasDeadLetters, IHasDeletion
{
    public ISeekService Seek => messages;

    public IDeletionService Deletion => deletion;

    public IDeadLetterService DeadLetters => messages;

    public BrokerInfo Info => info;
    public IQueueService Queues => queues;
    public IMessageService Messages => messages;
    public IPeekService Peek => messages;

    public ValueTask DisposeAsync() => amqp.DisposeAsync();
}
