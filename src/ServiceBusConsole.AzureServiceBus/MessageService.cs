using System.Runtime.CompilerServices;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using ServiceBusConsole.AzureServiceBus.Resources;

namespace ServiceBusConsole.AzureServiceBus;

internal sealed class MessageService(ServiceBusClient bus, ILoggerFactory loggerFactory) : IMessageService, IPeekService, ISeekService, IDeadLetterService
{
    private const int MaxBatch = 250;
    private readonly ILogger _logger = loggerFactory.CreateLogger<MessageService>();

    public Task<PeekKind> KindOfAsync(MessageSource source, CancellationToken ct = default) => Task.FromResult(PeekKind.NonDestructive);

    public IAsyncEnumerable<IReadOnlyList<MessageInfo>> PeekAsync(MessageSource source, int count, CancellationToken ct = default) =>
        PeekFromAsync(source, null, count, ct);

    public IAsyncEnumerable<IReadOnlyList<MessageInfo>> PeekFromAsync(MessageSource source, long position, int count, CancellationToken ct = default) =>
        PeekFromAsync(source, (long?)position, count, ct);

    private async IAsyncEnumerable<IReadOnlyList<MessageInfo>> PeekFromAsync(MessageSource source, long? fromSequenceNumber, int count,
        [EnumeratorCancellation] CancellationToken ct)
    {
        _logger.LogInformation("Peeking {Count} from {Source} starting at {From}", count, source.DisplayName, fromSequenceNumber);
        await using var receiver = CreateReceiver(source, ServiceBusReceiveMode.PeekLock);
        var peeked = 0;
        var from = fromSequenceNumber;
        while (peeked < count)
        {
            var batch = await receiver.PeekMessagesAsync(Math.Min(count - peeked, MaxBatch), from, ct);
            if (batch.Count == 0) break;
            peeked += batch.Count;
            from = batch[^1].SequenceNumber + 1;
            yield return [.. batch.Select(m => ServiceBusMessageInfo.From(m, MessageState.Peeked))];
        }
        _logger.LogInformation("Peeked {Count} messages", peeked);
    }

    public async IAsyncEnumerable<IReadOnlyList<MessageInfo>> ReceiveAndDeleteAsync(MessageSource source, int count,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        _logger.LogWarning("Receiving and deleting {Count} from {Source}", count, source.DisplayName);
        await using var receiver = CreateReceiver(source, ServiceBusReceiveMode.ReceiveAndDelete);
        var received = 0;
        while (received < count)
        {
            // A receive may return fewer messages than exist: wait longer for the first.
            var wait = TimeSpan.FromSeconds(received == 0 ? 5 : 1);
            var batch = await receiver.ReceiveMessagesAsync(Math.Min(count - received, MaxBatch), wait, ct);
            if (batch.Count == 0) break;
            received += batch.Count;
            yield return [.. batch.Select(m => ServiceBusMessageInfo.From(m, MessageState.Received))];
        }
        _logger.LogInformation("Received and deleted {Count} messages", received);
    }

    public ILockedMessages StartReceiving(MessageSource source, int count, CancellationToken ct = default)
    {
        _logger.LogInformation("Receiving {Count} with PeekLock from {Source}", count, source.DisplayName);
        // The returned LockedMessages owns the receiver and disposes it.
        var receiver = CreateReceiver(source, ServiceBusReceiveMode.PeekLock);
        return LockedMessages.StartReceive(receiver, count, loggerFactory.CreateLogger<LockedMessages>(), ct);
    }

    // Bounds how far Retry scans a dead-letter queue for the messages it was asked to lock.
    private const int MaxLockScan = 5000;

    public bool PassingRaisesDeliveryCount => true;

    public ILockedMessages StartLocking(MessageSource deadLetters, IReadOnlyCollection<MessageKey> keys, CancellationToken ct = default)
    {
        // Abandoning the messages it passes would dead-letter unrelated ones in an active queue.
        if (!deadLetters.IsDlq) throw new ArgumentException(Strings.MessageService_LockNeedsDeadLetters, nameof(deadLetters));
        _logger.LogInformation("Locking {Count} messages in {Source}", keys.Count, deadLetters.DisplayName);
        // The returned LockedMessages owns the receiver and disposes it.
        var receiver = CreateReceiver(deadLetters, ServiceBusReceiveMode.PeekLock);
        return LockedMessages.StartScan(receiver, keys, MaxLockScan, loggerFactory.CreateLogger<LockedMessages>(), ct);
    }

    public async IAsyncEnumerable<int> SendCopiesAsync(MessageSource source, IReadOnlyList<MessageInfo> messages,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await using var sender = bus.CreateSender(source.SendTarget);
        await foreach (var sent in SendInBatchesAsync(sender, messages, ct))
        {
            _logger.LogInformation("Sent {Sent}/{Total} copies to {Target}", sent, messages.Count, source.SendTarget);
            yield return sent;
        }
    }

    /// <summary>Sends copies of messages this service returned, in order and in as few batches as fit; yields the running total.</summary>
    public static async IAsyncEnumerable<int> SendInBatchesAsync(ServiceBusSender sender, IReadOnlyList<MessageInfo> messages,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var sent = 0;
        while (sent < messages.Count)
        {
            using var batch = await sender.CreateMessageBatchAsync(ct);
            var added = 0;
            while (sent + added < messages.Count && batch.TryAddMessage(new ServiceBusMessage(ServiceBusMessageInfo.RawOf(messages[sent + added]))))
                added++;
            if (added == 0)
                throw new InvalidOperationException(Strings.FormatMessageService_TooLarge(messages[sent].Key));
            await sender.SendMessagesAsync(batch, ct);
            sent += added;
            yield return sent;
        }
    }

    public async IAsyncEnumerable<int> SendAsync(string queueOrTopic, IReadOnlyList<OutgoingMessage> messages,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await using var sender = bus.CreateSender(queueOrTopic);
        var sent = 0;
        while (sent < messages.Count)
        {
            using var batch = await sender.CreateMessageBatchAsync(ct);
            var added = 0;
            while (sent + added < messages.Count && batch.TryAddMessage(ToServiceBus(messages[sent + added])))
                added++;
            if (added == 0)
                throw new InvalidOperationException(Strings.FormatMessageService_NewTooLarge(sent + 1));
            await sender.SendMessagesAsync(batch, ct);
            sent += added;
            _logger.LogInformation("Sent {Sent}/{Total} new messages to {Target}", sent, messages.Count, queueOrTopic);
            yield return sent;
        }
    }

    private static ServiceBusMessage ToServiceBus(OutgoingMessage message)
    {
        var sb = new ServiceBusMessage(message.Body)
        {
            ContentType = Unset(message.ContentType),
            Subject = Unset(message.Subject),
            CorrelationId = Unset(message.CorrelationId),
        };
        if (message.MessageId.Length > 0) sb.MessageId = message.MessageId;
        foreach (var (key, value) in message.Properties) sb.ApplicationProperties[key] = value;
        return sb;
    }

    private static string? Unset(string value) => value.Length == 0 ? null : value;

    // Order does not matter when deleting everything, so several receivers drain in parallel.
    private const int PurgeReceivers = 4;

    public async IAsyncEnumerable<int> PurgeAsync(MessageSource source, [EnumeratorCancellation] CancellationToken ct = default)
    {
        _logger.LogWarning("Purging all messages from {Source}", source.DisplayName);
        var total = 0;
        try
        {
            var receivers = Enumerable.Repeat(source, PurgeReceivers).Select(s => DrainAsync(s)).ToAsyncEnumerable();
            await foreach (var count in AsyncParallel.MergeAsync(receivers, PurgeReceivers, ct))
                yield return total += count;
        }
        finally
        {
            _logger.LogInformation("Purged {Count} messages from {Source}", total, source.DisplayName);
        }
    }

    private async IAsyncEnumerable<int> DrainAsync(MessageSource source, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await using var receiver = CreateReceiver(source, ServiceBusReceiveMode.ReceiveAndDelete);
        while (await receiver.ReceiveMessagesAsync(500, TimeSpan.FromSeconds(5), ct) is { Count: > 0 } batch)
            yield return batch.Count;
    }

    private ServiceBusReceiver CreateReceiver(MessageSource source, ServiceBusReceiveMode mode)
    {
        var options = new ServiceBusReceiverOptions
        {
            ReceiveMode = mode,
            SubQueue = source.IsDlq ? SubQueue.DeadLetter : SubQueue.None,
        };
        return source.Match(
            q => bus.CreateReceiver(q.Name, options),
            s => bus.CreateReceiver(s.Topic, s.Name, options));
    }
}
