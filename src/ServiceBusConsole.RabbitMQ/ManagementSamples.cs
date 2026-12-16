using EasyNetQ.Management.Client.Model;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>The management API's samples as <see cref="MetricPoint"/>s of a <see cref="MetricsWindow"/>.</summary>
internal static class ManagementSamples
{
    /// <summary>Message counters (publish, deliver_get) as the messages of each interval: the rise to the next sample.</summary>
    public static IReadOnlyList<MetricPoint> Counts(IReadOnlyList<MessageRateSample>? samples, MetricsWindow window)
    {
        var ordered = (samples ?? []).OrderBy(s => s.Timestamp).ToList();
        return
        [
            .. ordered.Zip(ordered.Skip(1), (from, to) => (Interval: window.IntervalOf(Utc(from.Timestamp)), Count: Math.Max(0, to.Sample - from.Sample)))
                .Where(c => c.Interval is not null)
                .GroupBy(c => c.Interval.GetValueOrDefault())
                .Select(g => new MetricPoint(g.Key, g.Sum(c => c.Count)))
                .OrderBy(p => p.Time),
        ];
    }

    /// <summary>Queue lengths as each interval's largest. The newest is stamped with the end of its increment, the window's end.</summary>
    public static IReadOnlyList<MetricPoint> Lengths(IReadOnlyList<LengthsSample>? samples, MetricsWindow window) =>
    [
        .. (samples ?? [])
            .Select(s => (Interval: window.IntervalOf(Utc(s.Timestamp) is var at && at == window.To ? at - window.Interval : at), s.Sample))
            .Where(s => s.Interval is not null)
            .GroupBy(s => s.Interval.GetValueOrDefault())
            .Select(g => new MetricPoint(g.Key, g.Max(s => s.Sample)))
            .OrderBy(p => p.Time),
    ];

    // The client reads the API's Unix milliseconds as a DateTime without a kind.
    private static DateTimeOffset Utc(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Utc));
}
