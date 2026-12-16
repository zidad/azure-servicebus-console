using EasyNetQ.Management.Client.Model;

namespace ServiceBusConsole.RabbitMQ.Tests;

public class ManagementSamplesTests
{
    private static readonly DateTimeOffset From = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
    private static readonly MetricsWindow Window = new(From, From.AddMinutes(3), TimeSpan.FromMinutes(1));

    private static DateTime At(int minute) => From.AddMinutes(minute).UtcDateTime;

    [Test]
    public void Counts_AreTheRiseToTheNextSample_InTheIntervalItStarts()
    {
        // Newest first, as the API returns them.
        MessageRateSample[] samples = [new(17, At(3)), new(12, At(2)), new(12, At(1)), new(5, At(0))];

        ManagementSamples.Counts(samples, Window).ShouldBe(
            [new(From, 7), new(From.AddMinutes(1), 0), new(From.AddMinutes(2), 5)]);
    }

    [Test]
    public void Counts_NeverFall_WhenACounterRestarts() =>
        ManagementSamples.Counts([new(40, At(0)), new(3, At(1))], Window).ShouldBe([new(From, 0)]);

    [Test]
    public void FinerSamples_AddUpPerInterval_AndLengthsKeepTheLargest()
    {
        var window = Window with { Interval = TimeSpan.FromMinutes(2) };

        ManagementSamples.Counts([new(0, At(0)), new(2, At(1)), new(5, At(2))], window).ShouldBe([new(From, 5)]);
        ManagementSamples.Lengths([new(4, At(0)), new(9, At(1)), new(1, At(2))], window).ShouldBe([new(From, 9), new(From.AddMinutes(2), 1)]);
    }

    [Test]
    public void TheNewestLength_StampedWithTheWindowsEnd_IsTheLastIntervals() =>
        ManagementSamples.Lengths([new(25, At(3)), new(10, At(2))], Window).ShouldBe([new(From.AddMinutes(2), 25)]);

    [Test]
    public void SamplesOutsideTheWindow_AndNone_GiveNoPoints()
    {
        ManagementSamples.Lengths([new(4, At(-5)), new(6, At(4))], Window).ShouldBeEmpty();
        ManagementSamples.Counts(null, Window).ShouldBeEmpty();
        ManagementSamples.Lengths(null, Window).ShouldBeEmpty();
    }
}
