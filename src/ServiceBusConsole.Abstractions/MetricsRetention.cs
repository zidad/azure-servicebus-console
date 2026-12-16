namespace ServiceBusConsole.Abstractions;

/// <summary>How far back a broker keeps metrics: of the whole broker, and of each queue or topic.</summary>
public readonly record struct MetricsRetention(TimeSpan Broker, TimeSpan Entity)
{
    public TimeSpan Of(MetricsScope scope) => scope is MetricsScope.Broker ? Broker : Entity;
}
