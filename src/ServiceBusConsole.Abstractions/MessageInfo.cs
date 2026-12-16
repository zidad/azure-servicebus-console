using System.Text;

namespace ServiceBusConsole.Abstractions;

/// <summary>
/// A received or peeked message and how this console holds it. Not sealed: a service derives from it to
/// keep its own message, so it can send exact copies.
/// </summary>
public record MessageInfo
{
    public required MessageKey Key { get; init; }

    public required MessageState State { get; init; }
    public string MessageId { get; init; } = "";
    /// <summary>Null when the message carries none: RabbitMQ stamps it only when the publisher or a broker interceptor sets it.</summary>
    public DateTimeOffset? EnqueuedTime { get; init; }
    public string ContentType { get; init; } = "";
    public string Subject { get; init; } = "";
    public ReadOnlyMemory<byte> Body { get; init; }
    public int DeliveryCount { get; init; }
    public string? DeadLetterReason { get; init; }

    /// <summary>Why it was dead-lettered, in words: "Message could not be consumed after 10 delivery attempts."</summary>
    public string? DeadLetterErrorDescription { get; init; }

    /// <summary>Application properties as text, without the <see cref="DeadLetterReason"/> and <see cref="DeadLetterErrorDescription"/>.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Properties { get; init; } = [];

    /// <summary>Fields of this transport's own, such as Service Bus's sequence number.</summary>
    public IReadOnlyList<TransportProperty> TransportProperties { get; init; } = [];

    public string BodyText => Encoding.UTF8.GetString(Body.Span);
}
