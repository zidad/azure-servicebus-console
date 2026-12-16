namespace ServiceBusConsole.Abstractions;

/// <summary>What an entity name names, where a broker lets a queue and a topic share one (RabbitMQ's queues and exchanges).</summary>
public enum EntityKind
{
    Queue,
    Topic,
}
