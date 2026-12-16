namespace ServiceBusConsole.Abstractions;

/// <summary>A broker whose queues count the messages waiting to be forwarded (Service Bus's transfer queue); RabbitMQ has none.</summary>
public interface IHasTransferQueues;
