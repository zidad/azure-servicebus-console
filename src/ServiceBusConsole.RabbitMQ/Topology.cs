using System.Text.Json;
using EasyNetQ.Management.Client;
using EasyNetQ.Management.Client.Model;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>A virtual host's queues and where their dead letters go, from the management API: a page of 100 queues per request, then its exchanges and bindings.</summary>
internal sealed class Topology(IManagementClient management, RabbitMqOptions options, string vhost)
{
    private const int PageSize = 100;

    /// <summary>Queues and their dead-letter routes; exchanges and bindings are read only when a queue has a dead-letter exchange.</summary>
    public async Task<(IReadOnlyList<Queue> Queues, DeadLetterRoutes Routes)> GetAsync(CancellationToken ct)
    {
        var queues = await GetQueuesAsync(ct);
        if (!queues.Any(HasDeadLetterExchange)) return (queues, DeadLetterRoutes.None);
        var (exchanges, bindings) = await GetBindingsAsync(ct);
        return (queues, Routes(queues, exchanges, bindings));
    }

    /// <summary>Everything, for listing exchanges as topics and their queues as subscriptions.</summary>
    public async Task<Routing> GetRoutingAsync(CancellationToken ct)
    {
        var queues = await GetQueuesAsync(ct);
        var (exchanges, bindings) = await GetBindingsAsync(ct);
        return new(queues, queues.Any(HasDeadLetterExchange) ? Routes(queues, exchanges, bindings) : DeadLetterRoutes.None, exchanges, bindings);
    }

    private async Task<IReadOnlyList<Queue>> GetQueuesAsync(CancellationToken ct)
    {
        var queues = new List<Queue>();
        for (var page = 1; ; page++)
        {
            var criteria = new PageCriteria(page, PageSize);
            var result = await RabbitMqErrors.Management(options, () => management.GetQueuesByPageAsync(vhost, criteria, cancellationToken: ct));
            queues.AddRange(result.Items);
            if (page >= result.PageCount) break;
        }
        return queues;
    }

    private async Task<(IReadOnlyList<Exchange> Exchanges, IReadOnlyList<Binding> Bindings)> GetBindingsAsync(CancellationToken ct) =>
        (await RabbitMqErrors.Management(options, () => management.GetExchangesAsync(vhost, ct)),
         await RabbitMqErrors.Management(options, () => management.GetBindingsAsync(vhost, ct)));

    private static DeadLetterRoutes Routes(IReadOnlyList<Queue> queues, IReadOnlyList<Exchange> exchanges, IReadOnlyList<Binding> bindings) =>
        DeadLetterRoutes.Resolve(
            [.. queues.Select(q => new QueueRoute(q.Name, DeadLetterSetting(q, "dead-letter-exchange"), DeadLetterSetting(q, "dead-letter-routing-key")))],
            exchanges.ToDictionary(e => e.Name, e => e.Type),
            bindings.Where(b => b.DestinationType == "queue").Select(b => new BindingRoute(b.Source, b.Destination, b.RoutingKey)));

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
