namespace ServiceBusConsole.Abstractions;

/// <summary>A broker that holds messages scheduled for later and counts them per queue (Service Bus); RabbitMQ has none.</summary>
public interface IHasScheduledMessages;
