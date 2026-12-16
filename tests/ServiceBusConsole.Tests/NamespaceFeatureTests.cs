namespace ServiceBusConsole.Tests;

/// <summary>What a page offers follows the features of the namespace it shows, not which kind of namespace it is.</summary>
[NotInParallel(nameof(NamespaceFeatureTests))]
public sealed class NamespaceFeatureTests
{
    private static readonly BrokerInfo Basic = AppHarness.AzureNamespace with
    {
        Name = "sb-legacy", Address = "sb-legacy.servicebus.windows.net", Properties = ServiceBusProperties(sku: "Basic"),
    };

    [Test]
    public async Task WithoutDeletion_NoDeleteButton_AndF9DoesNothing()
    {
        var app = new AppHarness();
        app.Queues.Queues.Add(new QueueInfo { Name = "orders" });
        await using var terminal = await app.OpenQueuesAsync();
        var frame = await terminal.WaitForTextAsync("Queues (1)", AppHarness.Timeout, Ct);
        frame.ContainsText("P  🧹 Purge DLQ").ShouldBeTrue(frame.ScreenText);
        frame.ContainsText("❌ Delete").ShouldBeFalse(frame.ScreenText);

        await terminal.SendKeyAsync(ConsoleKey.F9, '\0', cancellationToken: Ct);
        await Task.Delay(300, Ct);

        terminal.CurrentFrame.ContainsText("Delete queue").ShouldBeFalse(terminal.CurrentFrame.ScreenText);
        app.Queues.Deleted.ShouldBeEmpty();
    }

    [Test]
    public async Task WithoutScheduledOrTransferCounts_NoSuchColumns()
    {
        var app = new AppHarness();
        app.OpenNamespace = info => new FakeQueuesOnlyNamespace(info, app.Services);
        app.Queues.Queues.Add(new QueueInfo { Name = "orders", ActiveMessageCount = 1 });
        await using var terminal = await app.OpenQueuesAsync();

        var frame = await terminal.WaitForTextAsync("Queues (1)", AppHarness.Timeout, Ct);

        frame.ContainsText("Scheduled").ShouldBeFalse(frame.ScreenText);
        frame.ContainsText("Transfer").ShouldBeFalse(frame.ScreenText);
    }

    [Test]
    public async Task TopicsWithTheirOwnFields_ShowThem_WithoutScheduledOrTransferCounts()
    {
        var app = new AppHarness();
        app.OpenNamespace = info => new FakeTopicsNamespace(info, app.Services);
        app.Topics.Topics.Add(new TopicInfo { Name = "orders", SubscriptionCount = 1, Properties = [new("type", "Type", "topic")] });
        app.Topics.Subscriptions.Add(new SubscriptionInfo { Name = "created", TopicName = "orders", ActiveMessageCount = 2, Properties = [new("bindingKeys", "Binding keys", "order.created")] });
        await using var terminal = await app.OpenTopicsAsync();

        var frame = await terminal.WaitForTextAsync("Topics (1)", AppHarness.Timeout, Ct);
        frame.ContainsText("Scheduled").ShouldBeFalse(frame.ScreenText);
        frame.GetLine(Enumerable.Range(0, frame.Height).First(y => frame.GetLine(y).Contains("Topic "))).ShouldContain("Type");
        frame.GetLine(Enumerable.Range(0, frame.Height).First(y => frame.GetLine(y).Contains("│ orders"))).ShouldContain("topic");

        await AppHarness.WaitForTableFocusAsync(terminal);
        await terminal.SendKeyAsync(ConsoleKey.Enter, '\r', cancellationToken: Ct);

        frame = await terminal.WaitForTextAsync("order.created", AppHarness.Timeout, Ct);
        frame.ContainsText("Binding keys").ShouldBeTrue(frame.ScreenText);
        frame.ContainsText("Transfer").ShouldBeFalse(frame.ScreenText);
    }

    [Test]
    public async Task WithoutDeadLetters_NoDlqColumnPurgeOrTab_AndTheBrowserPeeksTheActiveQueue()
    {
        var app = new AppHarness();
        app.OpenNamespace = info => new FakeQueuesOnlyNamespace(info, app.Services);
        app.Queues.Queues.Add(new QueueInfo { Name = "orders", ActiveMessageCount = 1, DeadLetterMessageCount = 3 });
        app.Messages.Messages.Add(new MessageInfo { Key = MessageKey.From(1), State = MessageState.Peeked, Subject = "order-created" });
        await using var terminal = await app.OpenQueuesAsync();
        var frame = await terminal.WaitForTextAsync("Queues (1)", AppHarness.Timeout, Ct);
        frame.ContainsText("DLQ").ShouldBeFalse(frame.ScreenText);
        frame.ContainsText("Purge DLQ").ShouldBeFalse(frame.ScreenText);
        var queueTable = terminal.FocusKey;

        await terminal.SendKeyAsync(ConsoleKey.Enter, '\r', cancellationToken: Ct);
        frame = await terminal.WaitForTextAsync("order-created", AppHarness.Timeout, Ct);
        await AppHarness.WaitForTableFocusAsync(terminal, queueTable);

        frame.ContainsText("Dead-letter").ShouldBeFalse(frame.ScreenText);
        app.Messages.Peeked.ShouldBe([new MessageSource.Queue("orders")]);
        await terminal.SendKeyAsync(ConsoleKey.D2, '2', cancellationToken: Ct);
        await Task.Delay(300, Ct);
        app.Messages.Peeked.ShouldBe([new MessageSource.Queue("orders")]);
    }

    [Test]
    public async Task AQueueAPeekLeavesAlone_IsPeekedOnOpening_WhereOthersRequeue()
    {
        var app = new AppHarness();
        app.OpenNamespace = info => new FakeQueuesOnlyNamespace(info, app.Services);
        app.Messages.Kind = PeekKind.Requeues;
        app.Messages.NonDestructiveQueues.Add("audit");
        app.Queues.Queues.Add(new QueueInfo { Name = "audit", ActiveMessageCount = 1 });
        app.Messages.Messages.Add(new MessageInfo { Key = MessageKey.From(1), State = MessageState.Peeked, Subject = "order-created" });
        await using var terminal = await app.OpenQueuesAsync();
        await terminal.WaitForTextAsync("Queues (1)", AppHarness.Timeout, Ct);
        await AppHarness.WaitForTableFocusAsync(terminal);

        await terminal.SendKeyAsync(ConsoleKey.Enter, '\r', cancellationToken: Ct);

        var frame = await terminal.WaitForTextAsync("order-created", AppHarness.Timeout, Ct);
        frame.ContainsText("Not peeked").ShouldBeFalse(frame.ScreenText);
        app.Messages.Peeked.ShouldBe([new MessageSource.Queue("audit")]);
    }

    [Test]
    public async Task WhenAPeekRequeues_TheBrowserWaitsForP_AndSaysWhy()
    {
        var app = new AppHarness();
        app.OpenNamespace = info => new FakeQueuesOnlyNamespace(info, app.Services);
        app.Messages.Kind = PeekKind.Requeues;
        app.Queues.Queues.Add(new QueueInfo { Name = "orders", ActiveMessageCount = 1 });
        app.Messages.Messages.Add(new MessageInfo { Key = MessageKey.From(1), State = MessageState.Peeked, Subject = "order-created" });
        await using var terminal = await app.OpenQueuesAsync();
        await terminal.WaitForTextAsync("Queues (1)", AppHarness.Timeout, Ct);
        var queueTable = terminal.FocusKey;

        await terminal.SendKeyAsync(ConsoleKey.Enter, '\r', cancellationToken: Ct);
        // Nothing listed, so no table takes focus: wait for the browser to hold it.
        await AppHarness.WaitForSettledAsync(terminal, f => f.ContainsText("Not peeked") && terminal.FocusKey != queueTable);
        app.Messages.Peeked.ShouldBeEmpty();

        await terminal.SendKeyAsync(ConsoleKey.P, 'p', cancellationToken: Ct);
        await terminal.WaitForTextAsync("Peek messages", AppHarness.Timeout, Ct);
        await AppHarness.WaitForFocusAsync(terminal, focusOrder: "100");
        await terminal.SendKeyAsync(ConsoleKey.Enter, '\r', cancellationToken: Ct);

        await terminal.WaitForTextAsync("order-created", AppHarness.Timeout, Ct);
        app.Messages.Peeked.ShouldBe([new MessageSource.Queue("orders")]);
    }

    [Test]
    public async Task WithDeletion_DeleteButtonAndF9()
    {
        var app = new AppHarness();
        app.Queues.Queues.Add(new QueueInfo { Name = "orders" });
        await using var terminal = await app.OpenAzureAsync(ConsoleKey.F1, height: 30);
        var frame = await terminal.WaitForTextAsync("Queues (1)", AppHarness.Timeout, Ct);
        frame.ContainsText("D  ❌ Delete").ShouldBeTrue(frame.ScreenText);

        await terminal.SendKeyAsync(ConsoleKey.F9, '\0', cancellationToken: Ct);

        await terminal.WaitForTextAsync("Delete queue 'orders'?", AppHarness.Timeout, Ct);
        await terminal.SendKeyAsync(ConsoleKey.N, 'n', cancellationToken: Ct);
        await terminal.WaitUntilAsync(f => !f.ContainsText("Delete queue"), AppHarness.Timeout, cancellationToken: Ct);
        await AppHarness.WaitForTableFocusAsync(terminal);

        await terminal.SendKeyAsync(ConsoleKey.D, 'D', ConsoleModifiers.Shift, Ct);

        await terminal.WaitForTextAsync("Delete queue 'orders'?", AppHarness.Timeout, Ct);
    }

    [Test]
    public async Task QuestionMark_ListsThePageKeys_AndEscapeClosesThem()
    {
        var app = new AppHarness();
        app.Queues.Queues.Add(new QueueInfo { Name = "orders" });
        await using var terminal = await app.OpenAzureAsync(ConsoleKey.F1, height: 40);
        await terminal.WaitForTextAsync("Queues (1)", AppHarness.Timeout, Ct);
        var table = terminal.FocusKey;

        await terminal.SendKeyAsync(ConsoleKey.Oem2, '?', ConsoleModifiers.Shift, Ct);

        var help = await terminal.WaitForTextAsync("❓ Keys", AppHarness.Timeout, Ct);
        help.ContainsText("F9 Delete \\").ShouldBeTrue(help.ScreenText);
        help.ContainsText("Shift marks the keys").ShouldBeTrue(help.ScreenText);
        await AppHarness.WaitForFocusAsync(terminal, "1", table);
        await terminal.SendKeyAsync(ConsoleKey.Escape, '\u001b', cancellationToken: Ct);
        await terminal.WaitUntilAsync(f => !f.ContainsText("❓ Keys"), AppHarness.Timeout, cancellationToken: Ct);
        await AppHarness.WaitForTableFocusAsync(terminal);
        terminal.CurrentFrame.ContainsText("Queues (1)").ShouldBeTrue();
    }

    [Test]
    public async Task WithoutTopics_ConnectionPageOffersQueuesOnly()
    {
        var app = new AppHarness();
        app.Catalog.Connections.Add(AppHarness.Connection);
        app.Catalog.Brokers.Add(Basic);
        await using var terminal = await app.StartAsync();
        await AppHarness.WaitForTableFocusAsync(terminal);
        await app.SelectAzureNamespaceAsync(terminal, Basic);

        var frame = await terminal.WaitUntilAsync(f => f.ContainsText("1  📬 Queues") && f.ContainsText("📈 Metrics"), AppHarness.Timeout, cancellationToken: Ct);
        frame.ContainsText("2  📢 Topics").ShouldBeFalse(frame.ScreenText);
        frame.ContainsText("3  📥 All Subscriptions").ShouldBeFalse(frame.ScreenText);
        frame.ContainsText("m  📈 Metrics").ShouldBeTrue(frame.ScreenText);
        app.Current.Broker.ShouldBeOfType<FakeBasicNamespace>();
    }

    [Test]
    public async Task SwitchingFromTopicsToANamespaceWithoutThem_OpensItsQueues()
    {
        var app = new AppHarness();
        app.Queues.Queues.Add(new QueueInfo { Name = "orders" });
        app.Topics.Topics.Add(new TopicInfo { Name = "order-events" });
        app.Catalog.Brokers.Add(Basic);
        await using var terminal = await app.OpenAzureAsync(ConsoleKey.F2, height: 30);
        await terminal.WaitForTextAsync("Topics (1)", AppHarness.Timeout, Ct);

        await AppHarness.ClickTextAsync(terminal, "sb-orders-dev");
        await terminal.WaitForTextAsync("Go to", AppHarness.Timeout, Ct);
        await AppHarness.ClickTextAsync(terminal, "🌐 sb-legacy");

        await terminal.WaitUntilAsync(f => f.GetLine(0).Contains("🌐 sb-legacy  ›  📬 Queues (1)"), AppHarness.Timeout, cancellationToken: Ct);
        app.Current.Broker.ShouldBeOfType<FakeBasicNamespace>();
    }

    [Test]
    public async Task SwitchingNamespace_DisposesThePreviousOne()
    {
        var app = new AppHarness();
        var opened = new List<FakeBroker>();
        app.OpenNamespace = info =>
        {
            var ns = FakeBroker.For(info, app.Services);
            opened.Add(ns);
            return ns;
        };
        app.Queues.Queues.Add(new QueueInfo { Name = "orders" });
        await using var terminal = await app.OpenAzureAsync(ConsoleKey.F1, height: 30);
        await terminal.WaitForTextAsync("Queues (1)", AppHarness.Timeout, Ct);

        opened.Select(ns => (ns.Info.Name, ns.Disposed)).ShouldBe([("localhost", true), ("sb-orders-dev", false)]);
    }
}
