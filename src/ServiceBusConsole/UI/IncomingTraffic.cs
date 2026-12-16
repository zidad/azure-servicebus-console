using System.Globalization;
using Microsoft.Extensions.Logging;

namespace ServiceBusConsole.UI;

/// <summary>
/// Up to the last 24 hours of incoming messages per queue and topic, as far back as the broker keeps them (<see cref="Span"/>),
/// in 24 steps, for a list page's sparkline column: cached first, then
/// live, then reloaded every <see cref="LiveCountsOptions.TrafficInterval"/>. One Azure Monitor request per load,
/// whatever the number of entities. Call from the page's dispatcher; <see cref="Changed"/> runs there too.
/// </summary>
public sealed class IncomingTraffic(IMetricsService metrics, LiveCountsOptions options, ILogger logger) : IDisposable
{
    public static readonly TimeSpan MaxSpan = TimeSpan.FromHours(24);
    private const int Steps = 24;

    /// <summary><see cref="MaxSpan"/> until the broker's retention is known.</summary>
    public TimeSpan Span { get; private set; } = MaxSpan;

    /// <summary>"24 h", "1 h", "30 min".</summary>
    public string SpanText => Span >= TimeSpan.FromHours(1)
        ? UIStrings.FormatIncomingTraffic_Hours(Span.TotalHours.ToString("0", CultureInfo.InvariantCulture))
        : UIStrings.FormatIncomingTraffic_Minutes(Span.TotalMinutes.ToString("0", CultureInfo.InvariantCulture));

    private readonly CancellationTokenSource _cts = new();

    public EntityTraffic? Traffic { get; private set; }

    /// <summary>Render; after each load.</summary>
    public required Func<Task> Changed { get; init; }

    public IReadOnlyList<MetricPoint> Of(string entity, EntityKind kind) => Traffic?.Of(entity, kind) ?? [];

    /// <summary>Loads, then keeps reloading until <see cref="Dispose"/>; a failed load keeps what was shown.</summary>
    public async Task RunAsync()
    {
        var token = _cts.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    Span = TimeSpan.FromTicks(Math.Min(MaxSpan.Ticks, (await metrics.GetRetentionAsync(token)).Entity.Ticks));
                    await foreach (var traffic in metrics.GetIncomingByEntityAsync(MetricsWindow.Last(Span, Span / Steps, DateTimeOffset.UtcNow), token))
                    {
                        Traffic = traffic;
                        await Changed();
                    }
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Loading incoming messages per entity failed; retrying");
                }
                await Task.Delay(options.TrafficInterval, token);
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
