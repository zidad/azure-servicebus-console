using System.Text.Json;
using EasyNetQ.Management.Client;
using EasyNetQ.Management.Client.Model;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>A virtual host's queues and where their dead letters go, from the management API: a page of 100 queues per request, then its exchanges and bindings.</summary>
internal sealed class Topology(IManagementClient management, RabbitMqOptions options, string vhost)
{
    private const int PageSize = 100;

    public async Task<(IReadOnlyList<Queue> Queues, DeadLetterRoutes Routes)> GetAsync(CancellationToken ct)
    {
        var queues = new List<Queue>();
        for (var page = 1; ; page++)
        {
            var criteria = new PageCriteria(page, PageSize);
            var result = await RabbitMqErrors.Management(options, () => management.GetQueuesByPageAsync(vhost, criteria, cancellationToken: ct));
            queues.AddRange(result.Items);
            if (page >= result.PageCount) break;
        }
        if (!queues.Any(q => DeadLetterSetting(q, "dead-letter-exchange") is not null)) return (queues, DeadLetterRoutes.None);

        var exchanges = await RabbitMqErrors.Management(options, () => management.GetExchangesAsync(vhost, ct));
        var bindings = await RabbitMqErrors.Management(options, () => management.GetBindingsAsync(vhost, ct));
        var routes = DeadLetterRoutes.Resolve(
            [.. queues.Select(q => new QueueRoute(q.Name, DeadLetterSetting(q, "dead-letter-exchange"), DeadLetterSetting(q, "dead-letter-routing-key")))],
            exchanges.ToDictionary(e => e.Name, e => e.Type),
            bindings.Where(b => b.DestinationType == "queue").Select(b => new BindingRoute(b.Source, b.Destination, b.RoutingKey)));
        return (queues, routes);
    }

    public static bool HasDeadLetterExchange(Queue queue) => DeadLetterSetting(queue, "dead-letter-exchange") is not null;

    // The queue's x- argument wins over its policy's key of the same name.
    private static string? DeadLetterSetting(Queue queue, string key) =>
        queue.Arguments.TryGetValue($"x-{key}", out var argument) && Text(argument) is { } fromArgument
            ? fromArgument
            : queue.JsonExtensionData?.TryGetValue("effective_policy_definition", out var policy) == true
              && policy.ValueKind == JsonValueKind.Object && policy.TryGetProperty(key, out var value)
                ? Text(value)
                : null;

    private static string? Text(object? value) => value switch
    {
        string text => text,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
        _ => null,
    };
}
