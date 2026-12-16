using System.Globalization;
using EasyNetQ.Management.Client.Model;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>The <see cref="BrokerInfo.Properties"/> of a virtual host and the properties of its queues, exchanges and bindings, by id.</summary>
internal static class RabbitMqProperties
{
    public const string Description = "description", DefaultQueueType = "defaultQueueType", Type = "type", Consumers = "consumers", State = "state", BindingKeys = "bindingKeys";

    public static IReadOnlyList<BrokerProperty> Of(Vhost vhost) =>
    [
        .. new[]
        {
            Known(DefaultQueueType, Strings.RabbitMqProperties_DefaultQueueType, vhost.DefaultQueueType is "undefined" ? null : vhost.DefaultQueueType),
            Known(Description, Strings.RabbitMqProperties_Description, vhost.Description),
        }.OfType<BrokerProperty>(),
    ];

    public static IReadOnlyList<EntityProperty> Of(Queue queue) =>
    [
        new(Type, Strings.RabbitMqProperties_Type, queue.Type.ToString().ToLowerInvariant()),
        new(Consumers, Strings.RabbitMqProperties_Consumers, queue.Consumers.ToString(CultureInfo.InvariantCulture)),
        .. string.IsNullOrEmpty(queue.State) ? [] : new[] { new EntityProperty(State, Strings.RabbitMqProperties_State, queue.State, Healthy: queue.State == "running") },
    ];

    public static IReadOnlyList<EntityProperty> Of(Exchange exchange) => [new(Type, Strings.RabbitMqProperties_Type, exchange.Type)];

    /// <summary>A queue's bindings to one exchange: their keys, which a fanout or headers exchange ignores.</summary>
    public static IReadOnlyList<EntityProperty> Of(IEnumerable<Binding> bindings) =>
        [new(BindingKeys, Strings.RabbitMqProperties_BindingKeys, string.Join(", ", bindings.Select(b => b.RoutingKey).Distinct()))];

    private static BrokerProperty? Known(string id, string label, string? value) => string.IsNullOrEmpty(value) ? null : new(id, label, value);
}
