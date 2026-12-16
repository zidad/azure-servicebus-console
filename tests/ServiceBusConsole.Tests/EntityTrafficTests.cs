namespace ServiceBusConsole.Tests;

public sealed class EntityTrafficTests
{
    private static readonly MetricsWindow Window = MetricsWindow.Last(TimeSpan.FromHours(1), TimeSpan.FromMinutes(30), DateTimeOffset.UnixEpoch);

    private static IReadOnlyList<MetricPoint> Points(double value) => [new(DateTimeOffset.UnixEpoch, value)];

    [Test]
    public void ATopic_IsLookedUpWithTheQueues_WhereTheyShareTheirNames() =>
        new EntityTraffic { Window = Window, Incoming = new Dictionary<string, IReadOnlyList<MetricPoint>> { ["Orders"] = Points(3) } }
            .Of("orders", EntityKind.Topic).ShouldBe(Points(3));

    [Test]
    public void ATopic_IsLookedUpApart_WhereTheBrokerNamesThemApart()
    {
        var traffic = new EntityTraffic
        {
            Window = Window,
            Incoming = new Dictionary<string, IReadOnlyList<MetricPoint>> { ["orders"] = Points(3) },
            Topics = new Dictionary<string, IReadOnlyList<MetricPoint>> { ["events"] = Points(5) },
        };

        traffic.Of("orders").ShouldBe(Points(3));
        traffic.Of("orders", EntityKind.Topic).ShouldBeEmpty();
        traffic.Of("events", EntityKind.Topic).ShouldBe(Points(5));
    }
}
