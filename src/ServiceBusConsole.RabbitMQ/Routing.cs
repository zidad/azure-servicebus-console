using EasyNetQ.Management.Client.Model;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>A virtual host's queues, exchanges and bindings, with its dead-letter routes.</summary>
internal sealed record Routing(IReadOnlyList<Queue> Queues, DeadLetterRoutes Routes, IReadOnlyList<Exchange> Exchanges, IReadOnlyList<Binding> Bindings)
{
    /// <summary>
    /// The exchanges listed as topics: not the default exchange, which every queue is bound to by name, nor an internal one,
    /// which clients can't publish to; the built-in <c>amq.*</c> ones only when a queue is bound to them.
    /// </summary>
    public IEnumerable<Exchange> Topics => Exchanges.Where(e =>
        e.Name != "" && !e.Internal && (!e.Name.StartsWith("amq.", StringComparison.Ordinal) || QueueBindings.Any(b => b.Source == e.Name)));

    public IEnumerable<Binding> QueueBindings => Bindings.Where(b => b.DestinationType == "queue" && b.Source != "");
}
