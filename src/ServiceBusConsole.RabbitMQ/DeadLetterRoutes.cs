namespace ServiceBusConsole.RabbitMQ;

/// <summary>A queue's dead-letter settings: its argument, else its policy's. No exchange: the broker drops what it rejects.</summary>
internal readonly record struct QueueRoute(string Name, string? Exchange, string? RoutingKey);

internal readonly record struct BindingRoute(string Exchange, string Queue, string RoutingKey);

/// <summary>
/// Where each queue's rejected messages land: through its dead-letter exchange's bindings to one queue. Only a dead-letter
/// queue that serves one queue is that queue's dead-letter side; a shared one stays a queue of its own, since retrying
/// from it would send other queues' messages to this one.
/// </summary>
internal sealed class DeadLetterRoutes
{
    private readonly Dictionary<string, string> _deadLetterQueueOf;
    private readonly HashSet<string> _deadLetterQueues;

    private DeadLetterRoutes(Dictionary<string, string> deadLetterQueueOf)
    {
        _deadLetterQueueOf = deadLetterQueueOf;
        _deadLetterQueues = [.. deadLetterQueueOf.Values];
    }

    public static DeadLetterRoutes None { get; } = new([]);

    public string? DeadLetterQueueOf(string queue) => _deadLetterQueueOf.GetValueOrDefault(queue);

    /// <summary>Shown as its queue's dead-letter side, not listed itself.</summary>
    public bool IsDeadLetterQueue(string queue) => _deadLetterQueues.Contains(queue);

    /// <param name="exchangeTypes">Each exchange's type by name: direct, fanout, topic, headers.</param>
    public static DeadLetterRoutes Resolve(
        IReadOnlyCollection<QueueRoute> queues, IReadOnlyDictionary<string, string> exchangeTypes, IEnumerable<BindingRoute> bindings)
    {
        var names = queues.Select(q => q.Name).ToHashSet();
        var byExchange = bindings.ToLookup(b => b.Exchange);
        var routes = queues
            .Select(q => (q.Name, Target: Target(q, names, exchangeTypes, byExchange)))
            .Where(r => r.Target is not null && r.Target != r.Name)
            .Select(r => (r.Name, Target: r.Target ?? ""))
            .ToList();
        var shared = routes.GroupBy(r => r.Target).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return new(routes.Where(r => !shared.Contains(r.Target)).ToDictionary(r => r.Name, r => r.Target));
    }

    // Without a routing key of its own a message keeps the one it was published with: for a queue's own messages, its name.
    private static string? Target(QueueRoute queue, HashSet<string> names, IReadOnlyDictionary<string, string> exchangeTypes, ILookup<string, BindingRoute> byExchange)
    {
        if (queue.Exchange is not { } exchange) return null;
        var key = queue.RoutingKey ?? queue.Name;
        if (exchange.Length == 0) return names.Contains(key) ? key : null;
        var type = exchangeTypes.GetValueOrDefault(exchange, "");
        return byExchange[exchange].Where(b => Matches(type, b.RoutingKey, key)).Select(b => b.Queue).Distinct().ToList() is [var only] ? only : null;
    }

    private static bool Matches(string type, string bindingKey, string key) => type switch
    {
        "direct" => bindingKey == key,
        "topic" => TopicMatches(bindingKey.Split('.'), key.Split('.')),
        _ => true,
    };

    // * is one word, # zero or more.
    private static bool TopicMatches(ReadOnlySpan<string> pattern, ReadOnlySpan<string> words) => pattern switch
    {
        [] => words.IsEmpty,
        ["#", ..] => TopicMatches(pattern[1..], words) || (!words.IsEmpty && TopicMatches(pattern, words[1..])),
        [var first, ..] => !words.IsEmpty && (first == "*" || first == words[0]) && TopicMatches(pattern[1..], words[1..]),
    };
}
