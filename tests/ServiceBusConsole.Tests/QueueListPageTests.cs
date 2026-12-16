using Microsoft.Extensions.Logging.Abstractions;
using RazorConsole.Testing;
using Spectre.Console;

namespace ServiceBusConsole.Tests;

[NotInParallel(nameof(QueueListPageTests))]
public sealed class QueueListPageTests
{
    // Already in display order: the page keeps the first-loaded queue selected across re-sorts.
    private static AppHarness WithQueues()
    {
        var app = new AppHarness();
        app.Queues.Queues.AddRange(
        [
            new QueueInfo { Name = "payments", DeadLetterMessageCount = 3 },
            new QueueInfo { Name = "emails", ActiveMessageCount = 1 },
            new QueueInfo { Name = "orders", ActiveMessageCount = 12 },
        ]);
        return app;
    }

    private static int RowOf(TerminalFrame frame, string text)
        => Enumerable.Range(0, frame.Height).First(y => frame.GetLine(y).Contains(text));

    [Test]
    public async Task ChangedCounts_ShowUpWithoutRefresh_HighlightedUntilTheyFade()
    {
        var app = WithQueues();
        app.LiveCounts.Interval = TimeSpan.FromMilliseconds(50);
        await using var terminal = await app.OpenQueuesAsync();
        await terminal.WaitForTextAsync("Queues (3)", AppHarness.Timeout, Ct);

        app.Queues.Update("emails", q => q with { ActiveMessageCount = 7 });
        app.Queues.Add(new QueueInfo { Name = "refunds" });

        var frame = await terminal.WaitUntilAsync(f => f.GetLine(RowOf(f, "emails")).Contains(" 7 ") && f.ContainsText("refunds"), AppHarness.Timeout, cancellationToken: Ct);
        frame.ContainsText("Queues (4)").ShouldBeTrue(frame.ScreenText);
        var (x, y) = CellOf(frame, "emails", "7");
        Background(frame, x, y).ShouldNotBe(Color.Default);
        var (ox, oy) = CellOf(frame, "orders", "12");
        Background(frame, ox, oy).ShouldBe(Color.Default);

        await terminal.WaitUntilAsync(f => Background(f, x, y) == Color.Default, AppHarness.Timeout, cancellationToken: Ct);
    }

    [Test]
    public async Task FailedPoll_KeepsTheListAndShowsNoError_ThenRecovers()
    {
        var app = WithQueues();
        app.LiveCounts.Interval = TimeSpan.FromMilliseconds(50);
        await using var terminal = await app.OpenQueuesAsync();
        await terminal.WaitForTextAsync("Queues (3)", AppHarness.Timeout, Ct);
        var loads = app.Queues.Loads;

        app.Queues.LoadError = new InvalidOperationException("boom");
        await terminal.WaitUntilAsync(_ => app.Queues.Loads >= loads + 3, AppHarness.Timeout, cancellationToken: Ct);
        var frame = terminal.CurrentFrame;
        frame.ContainsText("boom").ShouldBeFalse(frame.ScreenText);
        frame.ContainsText("orders").ShouldBeTrue(frame.ScreenText);

        app.Queues.Update("orders", q => q with { ActiveMessageCount = 13 });
        app.Queues.LoadError = null;
        await terminal.WaitUntilAsync(f => f.GetLine(RowOf(f, "orders")).Contains(" 13 "), AppHarness.Timeout, cancellationToken: Ct);
    }

    private static Color Background(TerminalFrame frame, int x, int y) => frame[x, y].Style?.Background ?? Color.Default;

    // The count in a row; counts are right-aligned, so match it with the spaces around it.
    private static (int X, int Y) CellOf(TerminalFrame frame, string row, string count)
    {
        var y = RowOf(frame, row);
        return (frame.GetLine(y).IndexOf($" {count} ", StringComparison.Ordinal) + 1, y);
    }

    [Test]
    public async Task TransportFields_AreColumnsOfTheirOwn_AndAStatusShowsItsHealth()
    {
        var app = new AppHarness();
        app.Queues.Queues.AddRange(
        [
            new QueueInfo { Name = "orders", Properties = [new("type", "Type", "quorum"), new("state", "State", "running", Healthy: true)] },
            new QueueInfo { Name = "audit", Properties = [new("type", "Type", "stream"), new("state", "State", "down", Healthy: false)] },
        ]);
        await using var terminal = await app.OpenQueuesAsync();

        var frame = await terminal.WaitForTextAsync("Queues (2)", AppHarness.Timeout, Ct);

        frame.ContainsText("Type").ShouldBeTrue(frame.ScreenText);
        frame.ContainsText("State").ShouldBeTrue(frame.ScreenText);
        frame.GetLine(RowOf(frame, "orders")).ShouldContain("quorum");
        frame.GetLine(RowOf(frame, "orders")).ShouldContain($"{Icons.Health(true)} running");
        frame.GetLine(RowOf(frame, "audit")).ShouldContain($"{Icons.Health(false)} down");
    }

    [Test]
    public async Task ShowsQueues_WithDeadLetteredFirst()
    {
        var app = new AppHarness();
        app.Queues.Queues.AddRange(
        [
            new QueueInfo { Name = "orders", ActiveMessageCount = 12 },
            new QueueInfo { Name = "payments", DeadLetterMessageCount = 3 },
            new QueueInfo { Name = "emails", ActiveMessageCount = 1 },
        ]);
        await using var terminal = await app.OpenQueuesAsync();

        var frame = await terminal.WaitForTextAsync("Queues (3)", AppHarness.Timeout, Ct);

        frame.GetLine(RowOf(frame, "payments")).ShouldNotContain("💀");
        frame.GetLine(RowOf(frame, "payments")).ShouldContain(" 3 ");
        frame.ContainsText("💀 DLQ").ShouldBeTrue(frame.ScreenText);
        frame.GetLine(0).ShouldContain("🧪 Local Emulator  ›  🌐 localhost  ›  📬 Queues (3)");
        RowOf(frame, "payments").ShouldBeLessThan(RowOf(frame, "emails"));
        RowOf(frame, "emails").ShouldBeLessThan(RowOf(frame, "orders"));
    }

    [Test]
    public async Task Table_HasOneBorderAndNoColumnLines_MarksDeadLetters_AndTheHeaderSaysLive()
    {
        await using var terminal = await WithQueues().OpenQueuesAsync();

        var frame = await terminal.WaitUntilAsync(f => f.GetLine(0).Contains("● live"), AppHarness.Timeout, cancellationToken: Ct);

        frame.GetLine(1).Trim().ShouldBe(new string('─', frame.Width));
        frame.GetLine(2).ShouldStartWith(" 1 📬 Queues 3 ");
        frame.GetLine(3).ShouldStartWith("╭");
        frame.GetLine(3).ShouldNotContain("┬");
        foreach (var name in new[] { "/ to filter", "payments", "emails" })
            frame.GetLine(RowOf(frame, name)).Count(c => c == '│').ShouldBe(2, name);
        frame.GetLine(RowOf(frame, "payments")).ShouldStartWith("│ ●");
        frame.GetLine(RowOf(frame, "emails")).ShouldNotContain("●");
    }

    [Test]
    public async Task Tabs_CountTheSectionLive_AndTheOthersFromTheCache_AndTwoOpensTopics()
    {
        var app = WithQueues();
        await new FileCache(NullLogger<FileCache>.Instance, app.CacheDirectory).SaveAsync(
            CacheKeys.Topics(BrokerInfo.Emulator), [new TopicInfo { Name = "orders" }, new TopicInfo { Name = "refunds" }]);
        await using var terminal = await app.OpenQueuesAsync();

        // The cached Topics count can render a frame after the live Queues count.
        await terminal.WaitUntilAsync(f => f.ContainsText("Queues (3)") && f.GetLine(2).StartsWith(" 1 📬 Queues 3   2 📢 Topics 2   3 📥 All Subscriptions "),
            AppHarness.Timeout, cancellationToken: Ct);
        await AppHarness.WaitForTableFocusAsync(terminal);

        await terminal.SendKeyAsync(ConsoleKey.D2, '2', cancellationToken: Ct);

        await terminal.WaitUntilAsync(f => f.GetLine(0).Contains("📢 Topics"), AppHarness.Timeout, cancellationToken: Ct);
    }

    [Test]
    public async Task IncomingSparklines_OneRequestForAllQueues_NoneForTheEmulator()
    {
        var app = WithQueues();
        app.Metrics.TrafficEntities.AddRange(["payments", "orders"]);
        await using var terminal = await app.OpenAzureAsync(ConsoleKey.F1);

        static string Row(TerminalFrame f, string queue) =>
            Enumerable.Range(0, f.Height).Select(f.GetLine).First(l => l.StartsWith('│') && l.Contains($" {queue} "));
        var frame = await terminal.WaitUntilAsync(f => f.ContainsText("Queues (3)") && Row(f, "payments").Contains('█'),
            AppHarness.Timeout, cancellationToken: Ct);
        Row(frame, "orders").ShouldContain("█");
        Row(frame, "emails").ShouldNotContain("▁");
        app.Metrics.TrafficLoads.ShouldBe(1);

        await using var emulator = await WithQueues().OpenQueuesAsync();
        (await emulator.WaitForTextAsync("Queues (3)", AppHarness.Timeout, Ct)).ContainsText("Incoming · 24 h").ShouldBeFalse();
    }

    [Test]
    public void Sparkline_ScalesToTheHighest_ZeroIsTheLowestBlock()
    {
        ServiceBusConsole.Components.Sparkline.Of([0, 5, 10]).ShouldBe("▁▅█");
        ServiceBusConsole.Components.Sparkline.Of([0, 0]).ShouldBe("▁▁");
    }

    [Test]
    public async Task TypingFiltersTheList()
    {
        await using var terminal = await WithQueues().OpenQueuesAsync();
        await terminal.WaitForTextAsync("Queues (3)", AppHarness.Timeout, Ct);

        await terminal.TypeAsync("/pay", Ct);

        var frame = await terminal.WaitForTextAsync("Queues (1 of 3)", AppHarness.Timeout, Ct);
        frame.GetLine(RowOf(frame, "Queue ")).ShouldContain("🔍 pay");
        frame.ContainsText("payments").ShouldBeTrue();
        frame.ContainsText("orders").ShouldBeFalse();
    }

    [Test]
    public async Task SpaceOnFooterButton_ClicksIt_AndLeavesTheFilterAlone()
    {
        await using var terminal = await WithQueues().OpenAzureAsync(ConsoleKey.F1, height: 30);
        await terminal.WaitForTextAsync("Queues (3)", AppHarness.Timeout, Ct);
        for (var i = 0; i < 10 && AppHarness.FocusedAttribute(terminal, "data-focus-order") != "4"; i++) // the Delete button: ^r, D
        {
            var previous = terminal.FocusKey;
            await terminal.SendKeyAsync(ConsoleKey.Tab, '\t', cancellationToken: Ct);
            await terminal.WaitUntilAsync(f => terminal.FocusKey != previous, AppHarness.Timeout, cancellationToken: Ct);
        }

        await terminal.SendKeyAsync(ConsoleKey.Spacebar, ' ', cancellationToken: Ct);

        await terminal.WaitForTextAsync("Delete queue 'payments'?", AppHarness.Timeout, Ct);
        await terminal.SendKeyAsync(ConsoleKey.N, 'n', cancellationToken: Ct);
        var frame = await terminal.WaitUntilAsync(f => !f.ContainsText("Delete queue"), AppHarness.Timeout, cancellationToken: Ct);
        frame.ContainsText("Queues (3)").ShouldBeTrue(frame.ScreenText);
        frame.ContainsText("/ to filter").ShouldBeTrue(frame.ScreenText);
    }

    [Test]
    public async Task DeleteAsksForConfirmation_ThenDeletesSelectedQueue()
    {
        var app = WithQueues();
        await using var terminal = await app.OpenAzureAsync(ConsoleKey.F1, height: 30);
        await terminal.WaitForTextAsync("Queues (3)", AppHarness.Timeout, Ct);

        await terminal.SendKeyAsync(ConsoleKey.F9, '\0', cancellationToken: Ct);
        await terminal.WaitForTextAsync("Delete queue 'payments'?", AppHarness.Timeout, Ct);
        app.Queues.Deleted.ShouldBeEmpty();

        await AppHarness.ConfirmAsync(terminal);

        await terminal.WaitForTextAsync("Queues (2)", AppHarness.Timeout, Ct);
        app.Queues.Deleted.ShouldBe(["payments"]);
    }

    [Test]
    public async Task DeclinedDelete_KeepsQueue()
    {
        var app = WithQueues();
        await using var terminal = await app.OpenAzureAsync(ConsoleKey.F1, height: 30);
        await terminal.WaitForTextAsync("Queues (3)", AppHarness.Timeout, Ct);

        await terminal.SendKeyAsync(ConsoleKey.F9, '\0', cancellationToken: Ct);
        await terminal.WaitForTextAsync("Delete queue 'payments'?", AppHarness.Timeout, Ct);
        await terminal.SendKeyAsync(ConsoleKey.N, 'n', cancellationToken: Ct);

        await terminal.WaitUntilAsync(f => !f.ContainsText("Delete queue"), AppHarness.Timeout, cancellationToken: Ct);
        app.Queues.Deleted.ShouldBeEmpty();
    }

    [Test]
    public async Task LoadFailure_ShowsRetryHint()
    {
        var app = new AppHarness();
        app.Queues.LoadError = new InvalidOperationException("boom");
        await using var terminal = await app.OpenQueuesAsync();

        await terminal.WaitForTextAsync("Failed to load. Press ^r to retry.", AppHarness.Timeout, Ct);
    }

    [Test]
    public async Task FirewallBlock_IsExplained_InsteadOfTheRawResponse()
    {
        var app = new AppHarness();
        app.Queues.LoadError = new InvalidOperationException(ErrorTextTests.FirewallResponse);
        await using var terminal = await app.OpenQueuesAsync();

        var frame = await terminal.WaitForTextAsync("firewall blocks", AppHarness.Timeout, Ct);
        frame.ContainsText("<Error>").ShouldBeFalse(frame.ScreenText);
        frame.ContainsText("Status: 401").ShouldBeFalse(frame.ScreenText);
    }

    [Test]
    public async Task EnterOpensSelectedQueue()
    {
        await using var terminal = await WithQueues().OpenQueuesAsync();
        await terminal.WaitForTextAsync("Queues (3)", AppHarness.Timeout, Ct);

        await terminal.SendKeyAsync(ConsoleKey.Enter, '\r', cancellationToken: Ct);

        await terminal.WaitUntilAsync(f => !f.ContainsText("Queues (") && f.ContainsText("payments"), AppHarness.Timeout, cancellationToken: Ct);
    }

    [Test]
    public async Task ClickingHeader_CyclesAscendingDescendingOff()
    {
        await using var terminal = await WithQueues().OpenQueuesAsync();
        await terminal.WaitForTextAsync("Queues (3)", AppHarness.Timeout, Ct);

        await AppHarness.ClickTextAsync(terminal, "Active");
        var frame = await terminal.WaitForTextAsync("Active ▲", AppHarness.Timeout, Ct);
        RowOf(frame, "payments").ShouldBeLessThan(RowOf(frame, "emails"));
        RowOf(frame, "emails").ShouldBeLessThan(RowOf(frame, "orders"));

        await AppHarness.ClickTextAsync(terminal, "Active ▲");
        frame = await terminal.WaitForTextAsync("Active ▼", AppHarness.Timeout, Ct);
        RowOf(frame, "orders").ShouldBeLessThan(RowOf(frame, "emails"));
        RowOf(frame, "emails").ShouldBeLessThan(RowOf(frame, "payments"));

        // Off: no column sorted, neutral order by name.
        await AppHarness.ClickTextAsync(terminal, "Active ▼");
        frame = await terminal.WaitUntilAsync(f => f.ContainsText("Active") && !f.ContainsText("▲") && !f.ContainsText("▼"), AppHarness.Timeout, cancellationToken: Ct);
        RowOf(frame, "emails").ShouldBeLessThan(RowOf(frame, "orders"));
        RowOf(frame, "orders").ShouldBeLessThan(RowOf(frame, "payments"));
    }

    [Test]
    public async Task DefaultDlqSort_ShowsInHeader_AndClickTurnsItOff()
    {
        await using var terminal = await WithQueues().OpenQueuesAsync();
        var frame = await terminal.WaitUntilAsync(f => f.ContainsText("DLQ ▼") && f.ContainsText("Queues (3)"), AppHarness.Timeout, cancellationToken: Ct);
        RowOf(frame, "payments").ShouldBeLessThan(RowOf(frame, "emails"));

        await AppHarness.ClickTextAsync(terminal, "DLQ ▼");

        frame = await terminal.WaitUntilAsync(f => !f.ContainsText("▲") && !f.ContainsText("▼"), AppHarness.Timeout, cancellationToken: Ct);
        RowOf(frame, "emails").ShouldBeLessThan(RowOf(frame, "orders"));
        RowOf(frame, "orders").ShouldBeLessThan(RowOf(frame, "payments"));
    }

    [Test]
    public async Task ClickingAnotherHeader_StartsAscendingOnThatColumn()
    {
        await using var terminal = await WithQueues().OpenQueuesAsync();
        await terminal.WaitForTextAsync("Queues (3)", AppHarness.Timeout, Ct);

        await AppHarness.ClickTextAsync(terminal, "Active");
        await terminal.WaitForTextAsync("Active ▲", AppHarness.Timeout, Ct);
        await AppHarness.ClickTextAsync(terminal, "Queue ");

        var frame = await terminal.WaitForTextAsync("Queue ▲", AppHarness.Timeout, Ct);
        frame.ContainsText("Active ▲").ShouldBeFalse();
        RowOf(frame, "emails").ShouldBeLessThan(RowOf(frame, "orders"));
        RowOf(frame, "orders").ShouldBeLessThan(RowOf(frame, "payments"));
    }

    [Test]
    public async Task Sorting_KeepsSelectedQueue()
    {
        await using var terminal = await WithQueues().OpenAzureAsync(ConsoleKey.F1, height: 30);
        await terminal.WaitForTextAsync("Queues (3)", AppHarness.Timeout, Ct);

        await AppHarness.ClickTextAsync(terminal, "Active");
        await AppHarness.ClickTextAsync(terminal, "Active ▲");
        await terminal.WaitForTextAsync("Active ▼", AppHarness.Timeout, Ct);
        await AppHarness.WaitForTableFocusAsync(terminal);
        await terminal.SendKeyAsync(ConsoleKey.F9, '\0', cancellationToken: Ct);

        await terminal.WaitForTextAsync("Delete queue 'payments'?", AppHarness.Timeout, Ct);
    }

    [Test]
    public async Task GoingBack_KeepsTheOpenedQueueSelected_WithCachedRows()
    {
        var app = WithQueues();
        app.OpenNamespace = info => new CachedQueuesNamespace(FakeBroker.For(info, app.Services), app.Cache);
        await using var terminal = await app.OpenQueuesAsync();
        await AppHarness.WaitForSettledAsync(terminal, f => f.ContainsText("Queues (3)") && f.ContainsText("● live"));
        await terminal.SendKeyAsync(ConsoleKey.DownArrow, '\0', cancellationToken: Ct);
        await terminal.SendKeyAsync(ConsoleKey.Enter, '\r', cancellationToken: Ct);
        await AppHarness.WaitForSettledAsync(terminal, f => f.GetLine(0).Contains("emails") && f.ContainsText("No messages"));

        await terminal.SendKeyAsync(ConsoleKey.Escape, '\u001b', cancellationToken: Ct);
        await AppHarness.WaitForTableFocusAsync(terminal);
        await AppHarness.WaitForSettledAsync(terminal, f => f.ContainsText("Queues (3)") && f.ContainsText("● live"));
        await terminal.SendKeyAsync(ConsoleKey.Enter, '\r', cancellationToken: Ct);

        await terminal.WaitUntilAsync(f => !f.ContainsText("Queues (") && f.GetLine(0).Contains("emails"), AppHarness.Timeout, cancellationToken: Ct);
    }

    // The real opener caches listings (CachingBrokerDecorator): going back shows cached rows first.
    private sealed class CachedQueuesNamespace(IBroker inner, FileCache cache) : IBroker
    {
        public BrokerInfo Info => inner.Info;
        public IQueueService Queues { get; } = new CachingBrokerDecorator(cache).Decorate(inner.Info, inner.Queues);
        public IMessageService Messages => inner.Messages;
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
