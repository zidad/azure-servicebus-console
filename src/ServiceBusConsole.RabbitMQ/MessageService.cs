using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using EasyNetQ.Management.Client;
using QueueType = EasyNetQ.Management.Client.Model.QueueType;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>Messages over AMQP: a channel per operation, publishes confirmed by the broker. Queue types from the management API.</summary>
internal sealed class MessageService(AmqpConnection amqp, IManagementClient management, RabbitMqOptions options, Topology topology, ILogger<MessageService> logger)
    : IMessageService, IPeekService, ISeekService, IDeadLetterService
{
    private const int PageSize = 100;

    // A stream doesn't say where it ends: a peek ends once no message arrived for this long.
    private static readonly TimeSpan StreamIdle = TimeSpan.FromSeconds(1);

    public async Task<PeekKind> KindOfAsync(MessageSource source, CancellationToken ct = default) =>
        await TypeOfAsync(await QueueOfAsync(source, ct), ct) == QueueType.Stream ? PeekKind.NonDestructive : PeekKind.Requeues;

    /// <summary>
    /// Takes the messages without acknowledging them, then puts them all back in order: they come back redelivered. A nack
    /// leaves a quorum queue's delivery count alone; a channel closed while holding them would raise it.
    /// A stream is read from its first offset instead, and keeps its messages.
    /// </summary>
    public async IAsyncEnumerable<IReadOnlyList<MessageInfo>> PeekAsync(MessageSource source, int count, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var queue = await QueueOfAsync(source, ct);
        logger.LogInformation("Peeking {Count} from {Queue}", count, queue);
        var pages = await TypeOfAsync(queue, ct) == QueueType.Stream ? PeekStreamAsync(queue, "first", count, ct) : PeekQueueAsync(queue, count, ct);
        await foreach (var page in pages)
            yield return page;
    }

    /// <summary>A stream from <paramref name="position"/>, its offset; other queues keep no numbers to start at.</summary>
    public async IAsyncEnumerable<IReadOnlyList<MessageInfo>> PeekFromAsync(
        MessageSource source, long position, int count, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var queue = await QueueOfAsync(source, ct);
        if (await TypeOfAsync(queue, ct) != QueueType.Stream) throw new InvalidOperationException(Strings.FormatMessageService_SeekNeedsStream(queue));
        logger.LogInformation("Peeking {Count} from {Queue} at offset {Offset}", count, queue, position);
        await foreach (var page in PeekStreamAsync(queue, position, count, ct))
            yield return page;
    }

    private async IAsyncEnumerable<IReadOnlyList<MessageInfo>> PeekQueueAsync(string queue, int count, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var channel = await amqp.OpenChannelAsync(confirms: false, ct);
        try
        {
            await foreach (var page in GetAsync(channel, queue, count, autoAck: false, MessageState.Peeked, ct))
                yield return page;
        }
        finally
        {
            // Tag 0 with multiple: every message this channel holds.
            if (channel.IsOpen) await channel.BasicNackAsync(0, multiple: true, requeue: true, CancellationToken.None);
        }
    }

    /// <param name="offset">Where to start: <c>first</c>, or an offset.</param>
    private async IAsyncEnumerable<IReadOnlyList<MessageInfo>> PeekStreamAsync(string queue, object offset, int count, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var channel = await amqp.OpenChannelAsync(confirms: false, ct);
        await channel.BasicQosAsync(0, (ushort)Math.Min(count, PageSize), global: false, ct);
        var deliveries = Channel.CreateUnbounded<MessageInfo>();
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            deliveries.Writer.TryWrite(RabbitMqMessageInfo.FromStream(delivery));
            // On a stream an ack removes nothing: it lets the broker send the next one.
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
        };
        await channel.BasicConsumeAsync(queue, autoAck: false, consumerTag: "", noLocal: false, exclusive: false,
            arguments: new Dictionary<string, object?> { ["x-stream-offset"] = offset }, consumer, ct);

        var page = new List<MessageInfo>();
        for (var n = 0; n < count && await NextAsync(deliveries.Reader, ct) is { } message; n++)
        {
            page.Add(message);
            if (page.Count < PageSize) continue;
            yield return page;
            page = [];
        }
        if (page.Count > 0) yield return page;
    }

    private static async Task<MessageInfo?> NextAsync(ChannelReader<MessageInfo> deliveries, CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(StreamIdle);
        try
        {
            return await deliveries.ReadAsync(idle.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public async IAsyncEnumerable<IReadOnlyList<MessageInfo>> ReceiveAndDeleteAsync(
        MessageSource source, int count, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var queue = await ConsumableAsync(source, ct);
        logger.LogWarning("Receiving and deleting {Count} from {Queue}", count, queue);
        await using var channel = await amqp.OpenChannelAsync(confirms: false, ct);
        await foreach (var page in GetAsync(channel, queue, count, autoAck: true, MessageState.Received, ct))
            yield return page;
    }

    public ILockedMessages StartReceiving(MessageSource source, int count, CancellationToken ct = default)
    {
        logger.LogInformation("Receiving {Count} from {Source} unacknowledged", count, source.DisplayName);
        return LockedMessages.Start(amqp, ConsumableAsync(source, ct), count, logger, ct);
    }

    /// <summary>
    /// Receives from the front, holding the messages at the positions <paramref name="keys"/> name (a peek's delivery tags,
    /// which count from 1 on each channel) and giving back the ones it passes once it has them all.
    /// </summary>
    // A requeueing nack leaves x-delivery-count alone; only a closed channel raises it.
    public bool PassingRaisesDeliveryCount => false;

    public ILockedMessages StartLocking(MessageSource deadLetters, IReadOnlyCollection<MessageKey> keys, CancellationToken ct = default)
    {
        logger.LogInformation("Locking {Count} dead letters of {Source} by a scan", keys.Count, deadLetters.DisplayName);
        return LockedMessages.StartScan(amqp, ConsumableAsync(deadLetters, ct), keys, logger, ct);
    }

    public async IAsyncEnumerable<int> SendCopiesAsync(
        MessageSource source, IReadOnlyList<MessageInfo> messages, [EnumeratorCancellation] CancellationToken ct = default)
    {
        // A subscription's copies go to its exchange as they were first published, as Service Bus sends them to the topic.
        Func<MessageInfo, Target> target = source.Match<Func<MessageInfo, Target>>(
            q => _ => Target.Queue(q.Name),
            s => m => new Target(s.Topic, RabbitMqMessageInfo.OriginalRoutingKey(m)));
        await using var channel = await amqp.OpenChannelAsync(confirms: true, ct);
        var sent = 0;
        foreach (var chunk in messages.Chunk(PageSize))
        {
            foreach (var message in chunk)
                await PublishAsync(channel, target(message), RabbitMqMessageInfo.CopyOf(message), message.Body, ct);
            sent += chunk.Length;
            logger.LogInformation("Sent {Sent}/{Total} copies to {Target}", sent, messages.Count, source.SendTarget);
            yield return sent;
        }
    }

    public async IAsyncEnumerable<int> SendAsync(string queueOrTopic, IReadOnlyList<OutgoingMessage> messages, [EnumeratorCancellation] CancellationToken ct = default)
    {
        // A queue by that name wins over an exchange, as the command line resolves names; to an exchange the subject is the routing key.
        Func<OutgoingMessage, Target> target =
            await ExistsAsync((channel, c) => channel.QueueDeclarePassiveAsync(queueOrTopic, c), ct) ? _ => Target.Queue(queueOrTopic)
            : await ExistsAsync((channel, c) => channel.ExchangeDeclarePassiveAsync(queueOrTopic, c), ct) ? m => new Target(queueOrTopic, m.Subject)
            : throw new InvalidOperationException(Strings.FormatMessageService_NoQueueOrExchange(queueOrTopic, amqp.Vhost));
        await using var channel = await amqp.OpenChannelAsync(confirms: true, ct);
        var sent = 0;
        foreach (var chunk in messages.Chunk(PageSize))
        {
            foreach (var message in chunk)
                await PublishAsync(channel, target(message), PropertiesOf(message), message.Body, ct);
            sent += chunk.Length;
            logger.LogInformation("Sent {Sent}/{Total} new messages to {Queue}", sent, messages.Count, queueOrTopic);
            yield return sent;
        }
    }

    public async IAsyncEnumerable<int> PurgeAsync(MessageSource source, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var queue = await ConsumableAsync(source, ct);
        logger.LogWarning("Purging all messages from {Queue}", queue);
        await using var channel = await amqp.OpenChannelAsync(confirms: false, ct);
        var purged = await channel.QueuePurgeAsync(queue, ct);
        logger.LogInformation("Purged {Count} messages from {Queue}", purged, queue);
        yield return (int)purged;
    }

    private static async IAsyncEnumerable<IReadOnlyList<MessageInfo>> GetAsync(
        IChannel channel, string queue, int count, bool autoAck, MessageState state, [EnumeratorCancellation] CancellationToken ct)
    {
        var page = new List<MessageInfo>();
        for (var n = 0; n < count && await channel.BasicGetAsync(queue, autoAck, ct) is { } result; n++)
        {
            page.Add(RabbitMqMessageInfo.From(result, state));
            if (page.Count < PageSize) continue;
            yield return page;
            page = [];
        }
        if (page.Count > 0) yield return page;
    }

    // Straight to the queue through the default exchange; mandatory, so a missing queue fails instead of dropping it.
    private async Task PublishAsync(IChannel channel, Target target, BasicProperties properties, ReadOnlyMemory<byte> body, CancellationToken ct)
    {
        try
        {
            await channel.BasicPublishAsync(target.Exchange, target.RoutingKey, mandatory: true, properties, body, ct);
        }
        catch (PublishException e) when (e.IsReturn)
        {
            throw new InvalidOperationException(target.Exchange == ""
                ? Strings.FormatMessageService_NoQueue(target.RoutingKey, amqp.Vhost)
                : Strings.FormatMessageService_Unroutable(target.Exchange, target.RoutingKey), e);
        }
    }

    // A passive declare that finds nothing closes its channel, so each gets its own.
    private async Task<bool> ExistsAsync(Func<IChannel, CancellationToken, Task> declare, CancellationToken ct)
    {
        await using var channel = await amqp.OpenChannelAsync(confirms: false, ct);
        try
        {
            await declare(channel, ct);
            return true;
        }
        catch (OperationInterruptedException e) when (RabbitMqErrors.IsAmqpNotFound(e))
        {
            return false;
        }
    }

    // Where a publish goes: the default exchange routes a queue's own name to it.
    private readonly record struct Target(string Exchange, string RoutingKey)
    {
        public static Target Queue(string name) => new("", name);
    }

    private static BasicProperties PropertiesOf(OutgoingMessage message) => new()
    {
        MessageId = Unset(message.MessageId),
        ContentType = Unset(message.ContentType),
        Type = Unset(message.Subject),
        CorrelationId = Unset(message.CorrelationId),
        Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
        DeliveryMode = DeliveryModes.Persistent,
        Headers = message.Properties.Count == 0 ? null : message.Properties.ToDictionary(p => p.Key, p => (object?)Encoding.UTF8.GetBytes(p.Value)),
    };

    private static string? Unset(string value) => value.Length == 0 ? null : value;

    /// <summary>The queue, unless it is a stream: a stream keeps its messages, so it has nothing to receive or purge.</summary>
    private async Task<string> ConsumableAsync(MessageSource source, CancellationToken ct)
    {
        var queue = await QueueOfAsync(source, ct);
        return await TypeOfAsync(queue, ct) == QueueType.Stream ? throw new InvalidOperationException(Strings.FormatMessageService_Stream(queue)) : queue;
    }

    private async Task<QueueType> TypeOfAsync(string queue, CancellationToken ct)
    {
        try
        {
            return (await RabbitMqErrors.Management(options, () => management.GetQueueAsync(amqp.Vhost, queue, cancellationToken: ct))).Type;
        }
        catch (Exception e) when (RabbitMqErrors.IsNotFound(e))
        {
            throw new InvalidOperationException(Strings.FormatMessageService_NoQueue(queue, amqp.Vhost), e);
        }
    }

    // Every source is a queue: its own, a subscription's bound queue, or the one its dead letters go to.
    private async Task<string> QueueOfAsync(MessageSource source, CancellationToken ct)
    {
        var queue = source.Match(q => q.Name, s => s.Name);
        if (!source.IsDlq) return queue;
        var (_, routes) = await topology.GetAsync(ct);
        return routes.DeadLetterQueueOf(queue) ?? throw new InvalidOperationException(Strings.FormatMessageService_NoDeadLetterQueue(queue));
    }
}
