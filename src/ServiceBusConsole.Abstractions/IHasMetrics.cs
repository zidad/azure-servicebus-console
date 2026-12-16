namespace ServiceBusConsole.Abstractions;

/// <summary>A broker with metrics; the Service Bus emulator has none.</summary>
public interface IHasMetrics
{
    IMetricsService Metrics { get; }
}
