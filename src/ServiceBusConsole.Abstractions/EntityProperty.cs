namespace ServiceBusConsole.Abstractions;

/// <summary>A queue's field only some transports have (RabbitMQ: type, consumers, state), shown as a column of its own.</summary>
/// <param name="Id">Its name in JSON: <c>type</c>.</param>
/// <param name="Label">The column header.</param>
/// <param name="Healthy">For a status: whether it is the healthy one, which the UI marks.</param>
public sealed record EntityProperty(string Id, string Label, string Value, bool? Healthy = null);
