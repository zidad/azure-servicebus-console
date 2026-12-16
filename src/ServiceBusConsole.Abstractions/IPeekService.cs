namespace ServiceBusConsole.Abstractions;

/// <summary>Reads messages from the front without settling them.</summary>
public interface IPeekService
{
    /// <summary>What peeking <paramref name="source"/> does to its messages; RabbitMQ answers per queue (a stream reads without taking).</summary>
    Task<PeekKind> KindOfAsync(MessageSource source, CancellationToken ct = default);

    /// <summary>Peeks up to <paramref name="count"/> messages, one page per round trip.</summary>
    IAsyncEnumerable<IReadOnlyList<MessageInfo>> PeekAsync(MessageSource source, int count, CancellationToken ct = default);
}
