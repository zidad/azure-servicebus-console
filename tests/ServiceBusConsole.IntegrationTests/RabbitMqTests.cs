using System.Diagnostics;
using EasyNetQ.Management.Client;
using EasyNetQ.Management.Client.Model;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;

namespace ServiceBusConsole.IntegrationTests;

/// <summary>The RabbitMQ transport against a real broker: virtual hosts and queues over the management API, messages over AMQP.</summary>
[ClassDataSource<Brokers>(Shared = SharedType.PerTestSession)]
public sealed class RabbitMqTests(Brokers brokers)
{
    [Before(Test)]
    public void RequireBrokers() =>
        Skip.Unless(Brokers.Enabled, $"Needs Docker: set {Brokers.EnableVariable}=1 to run the RabbitMQ tests.");

    [Test]
    public async Task TheServer_ListsItsVirtualHosts_AndTheirQueuesWithCounts()
    {
        await DeclareAsync("it-list");
        await using var broker = brokers.OpenRabbitMq();
        await SendAsync(broker, "it-list", "a", "b");

        var server = await brokers.RabbitMqServer.GetConnectionsAsync(Ct).SingleAsync(Ct);
        var vhosts = await brokers.RabbitMqServer.GetBrokersAsync(server.Id ?? "", Ct).ToListAsync(Ct);

        vhosts.Select(v => v.Name).ShouldContain("/");
        // The management API's counts lag behind by its statistics interval.
        await Eventually(async () => (await broker.Queues.GetQueuesAsync(Ct).SingleAsync(q => q.Name == "it-list", Ct)).ActiveMessageCount == 2);
    }

    [Test]
    public async Task VirtualHostsAndQueues_CarryTheirSettings()
    {
        const string vhost = "it-settings";
        await brokers.Management.CreateVhostAsync(vhost, new VhostInfo(Description: "The shop", DefaultQueueType: EasyNetQ.Management.Client.Model.QueueType.Quorum), Ct);
        await brokers.Management.CreatePermissionAsync(vhost, brokers.RabbitMq.User, new PermissionInfo(), Ct);
        await DeclareAsync("orders", vhost: vhost);
        await DeclareAsync("audit", "stream", vhost: vhost);
        await using var broker = brokers.OpenRabbitMq(vhost);

        var server = await brokers.RabbitMqServer.GetConnectionsAsync(Ct).SingleAsync(Ct);
        var listed = await brokers.RabbitMqServer.GetBrokersAsync(server.Id ?? "", Ct).SingleAsync(v => v.Name == vhost, Ct);
        var queues = await broker.Queues.GetQueuesAsync(Ct).ToDictionaryAsync(q => q.Name, cancellationToken: Ct);

        listed.Properties.Select(p => (p.Id, p.Value)).ShouldBe([("defaultQueueType", "quorum"), ("description", "The shop")]);
        queues["orders"].Properties.Select(p => (p.Id, p.Value, p.Healthy)).ShouldBe([("type", "quorum", null), ("consumers", "0", null), ("state", "running", true)]);
        queues["audit"].Properties[0].Value.ShouldBe("stream");
    }

    [Test]
    public async Task AVirtualHostWithAnEscapedName_IsListedAndOpened()
    {
        const string vhost = "it shop/1";
        await CreateVhostAsync(vhost);
        await DeclareAsync("orders", vhost: vhost);
        await using var broker = brokers.OpenRabbitMq(vhost);

        await SendAsync(broker, "orders", "in the shop");

        var server = await brokers.RabbitMqServer.GetConnectionsAsync(Ct).SingleAsync(Ct);
        var listed = await brokers.RabbitMqServer.GetBrokersAsync(server.Id ?? "", Ct).SingleAsync(v => v.Name == vhost, Ct);
        listed.Address.ShouldEndWith("/it%20shop%2F1");
        (await broker.Queues.GetQueuesAsync(Ct).Select(q => q.Name).ToListAsync(Ct)).ShouldBe(["orders"]);
        (await PeekAsync(broker, "orders")).ShouldHaveSingleItem().BodyText.ShouldBe("in the shop");
    }

    [Test]
    public async Task Listing_PagesPastAHundredQueues()
    {
        const string vhost = "it-many";
        await CreateVhostAsync(vhost);
        foreach (var n in Enumerable.Range(1, 120))
            await DeclareAsync($"q-{n:000}", "classic", vhost: vhost);
        await using var broker = brokers.OpenRabbitMq(vhost);

        await Eventually(async () => await broker.Queues.GetQueuesAsync(Ct).CountAsync(Ct) == 120);
    }

    [Test]
    [Arguments("quorum")]
    [Arguments("classic")]
    public async Task Peek_ReturnsTheSentMessages_WithTheirProperties_AndPutsThemBack(string type)
    {
        var queue = $"it-peek-{type}";
        await DeclareAsync(queue, type);
        await using var broker = brokers.OpenRabbitMq();
        await broker.Messages.SendAsync(queue, [new OutgoingMessage
        {
            Body = "{\"id\":1}"u8.ToArray(), MessageId = "order-1", ContentType = "application/json", Subject = "order-created",
            CorrelationId = "c-1", Properties = [new("source", "it")],
        }], Ct).LastAsync(Ct);

        var first = await PeekAsync(broker, queue);
        var again = await PeekAsync(broker, queue);

        var message = first.ShouldHaveSingleItem();
        message.MessageId.ShouldBe("order-1");
        message.ContentType.ShouldBe("application/json");
        message.Subject.ShouldBe("order-created");
        message.BodyText.ShouldBe("{\"id\":1}");
        message.Properties.ShouldBe([new("source", "it")]);
        message.TransportProperties.Single(p => p.Id == "correlationId").Text.ShouldBe("c-1");
        message.TransportProperties.Single(p => p.Id == "redelivered").Text.ShouldBe("false");
        again.ShouldHaveSingleItem().TransportProperties.Single(p => p.Id == "redelivered").Text.ShouldBe("true");
        (await broker.ShouldBeAssignableTo<IHasPeek>().ShouldNotBeNull().Peek.KindOfAsync(Queue(queue), Ct)).ShouldBe(PeekKind.Requeues);
    }

    [Test]
    public async Task Peek_OfAnEmptyQueue_IsEmpty()
    {
        await DeclareAsync("it-peek-empty");
        await using var broker = brokers.OpenRabbitMq();

        (await PeekAsync(broker, "it-peek-empty")).ShouldBeEmpty();
        (await PeekAsync(broker, "it-peek-empty")).ShouldBeEmpty();
    }

    [Test]
    public async Task RepeatedPeeks_LeaveTheDeliveryCount_SoTheDeliveryLimitNeverDeadLettersThem()
    {
        await DeclareAsync("it-limit-dead");
        await DeclareAsync("it-limit", arguments: new()
        {
            ["x-delivery-limit"] = 1, ["x-dead-letter-exchange"] = "", ["x-dead-letter-routing-key"] = "it-limit-dead",
        });
        await using var broker = brokers.OpenRabbitMq();
        await SendAsync(broker, "it-limit", "peeked often");

        for (var i = 0; i < 5; i++)
            (await PeekAsync(broker, "it-limit")).ShouldHaveSingleItem().DeliveryCount.ShouldBe(0);

        (await ReceiveAllAsync(broker, "it-limit")).ShouldHaveSingleItem().BodyText.ShouldBe("peeked often");
        (await ReceiveAllAsync(broker, "it-limit-dead")).ShouldBeEmpty();
    }

    [Test]
    public async Task AStream_IsPeekedFromItsFirstOffset_AndKeepsItsMessages()
    {
        await DeclareAsync("it-stream", "stream");
        await using var broker = brokers.OpenRabbitMq();
        await SendAsync(broker, "it-stream", "a", "b", "c");

        var two = await PeekAsync(broker, "it-stream", count: 2);
        var all = await PeekAsync(broker, "it-stream");

        two.Select(m => m.BodyText).ShouldBe(["a", "b"]);
        two.Select(m => m.Key.Value).ShouldBe(["0", "1"]);
        two[1].TransportProperties.Single(p => p.Id == "offset").Text.ShouldBe("1");
        two[1].Properties.ShouldBeEmpty();
        all.Select(m => m.BodyText).ShouldBe(["a", "b", "c"]);
    }

    [Test]
    public async Task AStream_IsPeekedFromAnOffset_AndOtherQueuesSayTheyCannot()
    {
        await DeclareAsync("it-stream-seek", "stream");
        await DeclareAsync("it-seek-quorum");
        await using var broker = brokers.OpenRabbitMq();
        await SendAsync(broker, "it-stream-seek", "a", "b", "c", "d");
        var seek = broker.ShouldBeAssignableTo<IHasSeek>().ShouldNotBeNull().Seek;
        (await broker.ShouldBeAssignableTo<IHasPeek>().ShouldNotBeNull().Peek.KindOfAsync(Queue("it-stream-seek"), Ct)).ShouldBe(PeekKind.NonDestructive);

        var fromTwo = (await seek.PeekFromAsync(Queue("it-stream-seek"), 2, 100, Ct).ToListAsync(Ct)).SelectMany(p => p).ToList();
        var failure = await Should.ThrowAsync<InvalidOperationException>(async () => await seek.PeekFromAsync(Queue("it-seek-quorum"), 2, 100, Ct).ToListAsync(Ct));

        fromTwo.Select(m => (m.Key.Value, m.BodyText)).ShouldBe([("2", "c"), ("3", "d")]);
        failure.Message.ShouldBe("it-seek-quorum is not a stream: only a stream numbers its messages, so other queues are peeked from the front");
    }

    [Test]
    public async Task AStream_CannotBeReceivedOrPurged_AndStaysReadable()
    {
        await DeclareAsync("it-stream-keep", "stream");
        await using var broker = brokers.OpenRabbitMq();
        await SendAsync(broker, "it-stream-keep", "kept");
        const string message = "it-stream-keep is a stream: it keeps its messages, so they can be peeked but not received or purged";

        (await Should.ThrowAsync<InvalidOperationException>(() => ReceiveAllAsync(broker, "it-stream-keep"))).Message.ShouldBe(message);
        (await Should.ThrowAsync<InvalidOperationException>(async () => await broker.Messages.PurgeAsync(Queue("it-stream-keep"), Ct).LastAsync(Ct)))
            .Message.ShouldBe(message);
        await using (var locked = broker.Messages.StartReceiving(Queue("it-stream-keep"), 1, Ct))
            (await Should.ThrowAsync<InvalidOperationException>(async () => await locked.Held.ReadAllAsync(Ct).ToListAsync(Ct))).Message.ShouldBe(message);

        (await PeekAsync(broker, "it-stream-keep")).ShouldHaveSingleItem().BodyText.ShouldBe("kept");
    }

    [Test]
    public async Task Receiving_FromAMissingQueue_SaysSo()
    {
        await using var broker = brokers.OpenRabbitMq();

        var failure = await Should.ThrowAsync<InvalidOperationException>(() => ReceiveAllAsync(broker, "it-nowhere"));

        failure.Message.ShouldBe("No queue it-nowhere in virtual host /");
    }

    [Test]
    [Arguments("quorum")]
    [Arguments("classic")]
    public async Task Received_Messages_AreHeld_CompleteRemovesOne_AbandonReturnsTheOther(string type)
    {
        var queue = $"it-settle-{type}";
        await DeclareAsync(queue, type);
        await using var broker = brokers.OpenRabbitMq();
        await SendAsync(broker, queue, "complete me", "abandon me");

        await using (var locked = broker.Messages.StartReceiving(Queue(queue), 2, Ct))
        {
            var held = await locked.Held.ReadAllAsync(Ct).ToListAsync(Ct);
            held.Select(m => m.BodyText).ShouldBe(["complete me", "abandon me"]);
            held.ShouldAllBe(m => m.State == MessageState.Locked && locked.IsHeld(m.Key));

            await locked.CompleteAsync(held[0], Ct);
            await locked.AbandonAsync(held[1], Ct);

            locked.IsHeld(held[0].Key).ShouldBeFalse();
            await Should.ThrowAsync<MessageLockLostException>(() => locked.CompleteAsync(held[0], Ct));
        }

        (await ReceiveAllAsync(broker, queue)).Select(m => m.BodyText).ShouldBe(["abandon me"]);
    }

    [Test]
    [Arguments("quorum")]
    [Arguments("classic")]
    public async Task Disposing_GivesBackWhatIsStillHeld_InOrder(string type)
    {
        var queue = $"it-give-back-{type}";
        await DeclareAsync(queue, type);
        await using var broker = brokers.OpenRabbitMq();
        await SendAsync(broker, queue, "one", "two", "three");

        await using (var locked = broker.Messages.StartReceiving(Queue(queue), 10, Ct))
            (await locked.Held.ReadAllAsync(Ct).CountAsync(Ct)).ShouldBe(3);

        (await ReceiveAllAsync(broker, queue)).Select(m => m.BodyText).ShouldBe(["one", "two", "three"]);
    }

    [Test]
    public async Task AClosedConnection_LosesEveryHeldLock_AndTheNextOperationReconnects()
    {
        const string vhost = "it-locks";
        await CreateVhostAsync(vhost);
        await DeclareAsync("orders", vhost: vhost);
        await using var broker = brokers.OpenRabbitMq(vhost);
        await SendAsync(broker, "orders", "one", "two");

        await using (var locked = broker.Messages.StartReceiving(Queue("orders"), 2, Ct))
        {
            var held = await locked.Held.ReadAllAsync(Ct).ToListAsync(Ct);

            await CloseConnectionsAsync(vhost);

            (await locked.LockLost.ReadAllAsync(Ct).Take(2).ToListAsync(Ct)).ShouldBe(held.Select(m => m.Key), ignoreOrder: true);
            held.ShouldAllBe(m => !locked.IsHeld(m.Key));
            await Should.ThrowAsync<MessageLockLostException>(() => locked.CompleteAsync(held[0], Ct));
        }

        (await ReceiveAllAsync(broker, "orders")).Select(m => m.BodyText).ShouldBe(["one", "two"]);
    }

    [Test]
    public async Task Rejecting_SendsItToTheDeadLetterQueue_WithTheReason()
    {
        await DeclareAsync("it-dead");
        await DeclareAsync("it-dead-letters", arguments: new() { ["x-dead-letter-exchange"] = "", ["x-dead-letter-routing-key"] = "it-dead" });
        await using var broker = brokers.OpenRabbitMq();
        await SendAsync(broker, "it-dead-letters", "poison");

        await using (var locked = broker.Messages.StartReceiving(Queue("it-dead-letters"), 1, Ct))
            await locked.DeadLetterAsync(await locked.Held.ReadAsync(Ct), "unused", Ct);

        // The broker dead-letters after the reject returns.
        IReadOnlyList<MessageInfo> deadLetters = [];
        await Eventually(async () => (deadLetters = await PeekAsync(broker, "it-dead")).Count > 0);
        var dead = deadLetters.ShouldHaveSingleItem();
        dead.BodyText.ShouldBe("poison");
        dead.DeadLetterReason.ShouldBe("rejected");
        dead.DeadLetterErrorDescription.ShouldBe("Dead-lettered from queue it-dead-letters, 1 times");
    }

    [Test]
    public async Task ADeadLetterQueue_IsItsQueuesDeadLetterSide_NotARowOfItsOwn()
    {
        const string vhost = "it-dlx-list";
        await CreateDeadLetteringAsync(vhost);
        await using var broker = brokers.OpenRabbitMq(vhost);
        await SendAsync(broker, "orders.dlq", "dead one", "dead two");

        await Eventually(async () => await broker.Queues.GetQueuesAsync(Ct).ToListAsync(Ct) is var queues
            && queues.Select(q => q.Name).SequenceEqual(["orders", "payments"])
            && queues[0].DeadLetterMessageCount == 2 && queues[1].DeadLetterMessageCount == 0);
        broker.ShouldBeAssignableTo<IHasDeadLetters>();
    }

    [Test]
    public async Task DeadLettering_LandsOnTheQueuesDeadLetterSide_AndPurgingItLeavesTheQueue()
    {
        const string vhost = "it-dlx-reject";
        await CreateDeadLetteringAsync(vhost);
        await using var broker = brokers.OpenRabbitMq(vhost);
        await SendAsync(broker, "orders", "poison", "fine");

        await using (var locked = broker.Messages.StartReceiving(Queue("orders"), 1, Ct))
            await locked.DeadLetterAsync(await locked.Held.ReadAsync(Ct), "unused", Ct);

        IReadOnlyList<MessageInfo> deadLetters = [];
        await Eventually(async () => (deadLetters = await PeekAsync(broker, DeadLetters("orders"))).Count > 0);
        deadLetters.ShouldHaveSingleItem().DeadLetterReason.ShouldBe("rejected");
        (await broker.Messages.PurgeAsync(DeadLetters("orders"), Ct).LastAsync(Ct)).ShouldBe(1);
        (await PeekAsync(broker, DeadLetters("orders"))).ShouldBeEmpty();
        (await PeekAsync(broker, Queue("orders"))).ShouldHaveSingleItem().BodyText.ShouldBe("fine");
    }

    [Test]
    public async Task Metrics_CountWhatWasSentAndTaken_AndTheBacklogOfBothSides()
    {
        const string vhost = "it-metrics";
        await CreateDeadLetteringAsync(vhost);
        await using var broker = brokers.OpenRabbitMq(vhost);
        var metrics = broker.ShouldBeAssignableTo<IHasMetrics>().ShouldNotBeNull().Metrics;
        var orders = new MetricsScope.Entity("orders");
        // A counter's sample shows once its increment has passed; RabbitMQ keeps 5 s samples for 10 minutes.
        static MetricsWindow Window() => MetricsWindow.Last(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10), DateTimeOffset.UtcNow);

        await SendAsync(broker, "orders", "a", "b", "c");
        await using (var locked = broker.Messages.StartReceiving(Queue("orders"), 1, Ct))
            await locked.DeadLetterAsync(await locked.Held.ReadAsync(Ct), "unused", Ct);

        var seen = "";
        await Eventually(async () =>
        {
            var queue = await metrics.GetMetricsAsync(orders, Window(), Ct).SingleAsync(Ct);
            seen = $"incoming {queue.Incoming.Sum(p => p.Value)}, outgoing {queue.Outgoing.Sum(p => p.Value)}, "
                + $"active {string.Join(' ', queue.Active.Select(p => p.Value))}, dead-lettered {string.Join(' ', queue.DeadLettered.Select(p => p.Value))}";
            return queue.Incoming.Sum(p => p.Value) == 3 && queue.Outgoing.Sum(p => p.Value) >= 1
                && queue.Active is [.., { Value: >= 2 }] && queue.DeadLettered is [.., { Value: 1 }];
        }, () => seen);
        var window = Window();
        var vhostMetrics = await metrics.GetMetricsAsync(new MetricsScope.Broker(), window, Ct).SingleAsync(Ct);
        var traffic = await metrics.GetIncomingByEntityAsync(window, Ct).SingleAsync(Ct);

        (await metrics.GetRetentionAsync(Ct)).ShouldBe(new MetricsRetention(TimeSpan.FromDays(1), TimeSpan.FromHours(1)));
        vhostMetrics.Incoming.Sum(p => p.Value).ShouldBe(3);
        traffic.Of("orders").Sum(p => p.Value).ShouldBe(3);
        traffic.Of("payments").Sum(p => p.Value).ShouldBe(0);
    }

    [Test]
    public async Task LockingDeadLetters_HoldsTheChosenOnes_AndRetryMovesThemBackInOrder()
    {
        const string vhost = "it-dlx-retry";
        await CreateDeadLetteringAsync(vhost);
        await using var broker = brokers.OpenRabbitMq(vhost);
        await SendAsync(broker, "orders.dlq", "a", "b", "c", "d");
        var peeked = await PeekAsync(broker, DeadLetters("orders"));

        var deadLetters = broker.ShouldBeAssignableTo<IHasDeadLetters>().ShouldNotBeNull().DeadLetters;
        await using (var locked = deadLetters.StartLocking(DeadLetters("orders"), [peeked[1].Key, peeked[3].Key], Ct))
        {
            var held = await locked.Held.ReadAllAsync(Ct).ToListAsync(Ct);
            held.Select(m => m.BodyText).ShouldBe(["b", "d"]);

            (await broker.Messages.SendCopiesAsync(Queue("orders"), held, Ct).LastAsync(Ct)).ShouldBe(2);
            foreach (var message in held)
                await locked.CompleteAsync(message, Ct);
        }

        (await PeekAsync(broker, DeadLetters("orders"))).Select(m => m.BodyText).ShouldBe(["a", "c"]);
        (await PeekAsync(broker, Queue("orders"))).Select(m => m.BodyText).ShouldBe(["b", "d"]);
    }

    [Test]
    public async Task ADeadLetterPolicy_RoutesLikeTheArgument()
    {
        const string vhost = "it-dlx-policy";
        await CreateVhostAsync(vhost);
        await DeclareAsync("billing", vhost: vhost);
        await DeclareAsync("billing.dlq", vhost: vhost);
        await brokers.Management.CreatePolicyAsync(vhost, "billing-dlx",
            new PolicyInfo("^billing$", new PolicyDefinition(DeadLetterExchange: "", DeadLetterRoutingKey: "billing.dlq"), ApplyMode.Queues, 0), Ct);
        await using var broker = brokers.OpenRabbitMq(vhost);
        await SendAsync(broker, "billing.dlq", "dead");

        await Eventually(async () => await broker.Queues.GetQueuesAsync(Ct).ToListAsync(Ct) is [{ Name: "billing" } billing]
            && billing.DeadLetterMessageCount == 1);
        (await PeekAsync(broker, DeadLetters("billing"))).ShouldHaveSingleItem().BodyText.ShouldBe("dead");
    }

    [Test]
    public async Task AQueueWithoutADeadLetterQueue_SaysHowToGetOne()
    {
        const string vhost = "it-dlx-none";
        await CreateDeadLetteringAsync(vhost);
        await using var broker = brokers.OpenRabbitMq(vhost);

        var failure = await Should.ThrowAsync<InvalidOperationException>(() => PeekAsync(broker, DeadLetters("payments")));

        failure.Message.ShouldBe("payments has no dead-letter queue of its own: set x-dead-letter-exchange or a dead-letter policy routing to one queue");
    }

    [Test]
    public async Task DeletingAQueue_LeavesItsDeadLetterQueue_AsAQueueOfItsOwn()
    {
        const string vhost = "it-delete";
        await CreateDeadLetteringAsync(vhost);
        await using var broker = brokers.OpenRabbitMq(vhost);
        var deletion = broker.ShouldBeAssignableTo<IHasDeletion>().ShouldNotBeNull().Deletion;

        await deletion.DeleteQueueAsync("orders", Ct);

        (await broker.Queues.GetQueuesAsync(Ct).Select(q => q.Name).ToListAsync(Ct)).ShouldBe(["orders.dlq", "payments"]);
        (await Should.ThrowAsync<InvalidOperationException>(() => deletion.DeleteQueueAsync("orders", Ct))).Message
            .ShouldBe($"No queue orders in virtual host {vhost}");
    }

    [Test]
    public async Task Copies_KeepTheProperties_AndTheOriginalsStay()
    {
        const string trace = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";
        using var console = new Activity("console").Start();
        await DeclareAsync("it-copy");
        await using var broker = brokers.OpenRabbitMq();
        await broker.Messages.SendAsync("it-copy", [new OutgoingMessage
        {
            Body = "original"u8.ToArray(), MessageId = "m-1", Subject = "kind",
            Properties = [new("source", "it"), new("traceparent", trace)],
        }], Ct).LastAsync(Ct);
        var peeked = await PeekAsync(broker, "it-copy");

        (await broker.Messages.SendCopiesAsync(Queue("it-copy"), peeked, Ct).LastAsync(Ct)).ShouldBe(1);

        var both = await ReceiveAllAsync(broker, "it-copy");
        both.Select(m => (m.MessageId, m.Subject, m.BodyText)).ShouldBe([("m-1", "kind", "original"), ("m-1", "kind", "original")]);
        both[1].Properties.ShouldBe([new("source", "it"), new("traceparent", trace)], ignoreOrder: true);
    }

    [Test]
    public async Task Purge_RemovesEverything_AndCountsIt()
    {
        await DeclareAsync("it-purge");
        await using var broker = brokers.OpenRabbitMq();
        await SendAsync(broker, "it-purge", "a", "b", "c");

        (await broker.Messages.PurgeAsync(Queue("it-purge"), Ct).LastAsync(Ct)).ShouldBe(3);
        (await ReceiveAllAsync(broker, "it-purge")).ShouldBeEmpty();
    }

    [Test]
    public async Task Sending_ToNoQueueOrExchange_Fails()
    {
        await using var broker = brokers.OpenRabbitMq();

        var failure = await Should.ThrowAsync<InvalidOperationException>(() => SendAsync(broker, "it-missing", "lost"));

        failure.Message.ShouldBe("No queue or exchange it-missing in virtual host /");
    }

    [Test]
    public async Task AWrongPassword_IsRefused_ByBothApis()
    {
        await using var services = Brokers.RabbitMqWith(brokers.RabbitMq with { Password = "wrong" });
        await using var broker = Brokers.OpenRabbitMq(services, "/");
        var server = brokers.RabbitMq.Management.AbsoluteUri;

        var listing = await Should.ThrowAsync<InvalidOperationException>(async () =>
            await services.GetRequiredService<IConnectionCatalog>().GetBrokersAsync(server, Ct).ToListAsync(Ct));
        var sending = await Should.ThrowAsync<InvalidOperationException>(() => SendAsync(broker, "it-list", "refused"));

        listing.Message.ShouldBe($"RabbitMQ at {brokers.RabbitMq.Management.Authority} refused user {brokers.RabbitMq.User}: check rabbitmq.user and rabbitmq.password");
        sending.Message.ShouldBe($"RabbitMQ at {brokers.RabbitMq.Amqp.Authority} refused user {brokers.RabbitMq.User}: check rabbitmq.user and rabbitmq.password");
    }

    [Test]
    public async Task AUserWithoutPermissions_HasNoAccessToTheVirtualHost()
    {
        await brokers.Management.CreateUserAsync("it-nobody", UserInfo.ByPassword("it-nobody"), Ct);
        await using var services = Brokers.RabbitMqWith(brokers.RabbitMq with { User = "it-nobody", Password = "it-nobody" });
        await using var broker = Brokers.OpenRabbitMq(services, "/");

        var sending = await Should.ThrowAsync<InvalidOperationException>(() => SendAsync(broker, "it-list", "refused"));

        sending.Message.ShouldBe("User it-nobody has no access to virtual host /");
    }

    [Test]
    public async Task AnUnreachableServer_SaysWhichAddress()
    {
        var closed = new Uri("http://localhost:1");
        await using var services = Brokers.RabbitMqWith(brokers.RabbitMq with { Management = closed, Amqp = new("amqp://localhost:1") });
        await using var broker = Brokers.OpenRabbitMq(services, "/");

        var listing = await Should.ThrowAsync<InvalidOperationException>(async () =>
            await services.GetRequiredService<IConnectionCatalog>().GetBrokersAsync(closed.AbsoluteUri, Ct).ToListAsync(Ct));
        var sending = await Should.ThrowAsync<InvalidOperationException>(() => SendAsync(broker, "it-list", "lost"));

        listing.Message.ShouldBe("Can't reach the RabbitMQ management API at localhost:1: check rabbitmq.management");
        sending.Message.ShouldBe("Can't reach RabbitMQ at localhost:1: check rabbitmq.amqp");
    }

    [Test]
    public async Task Exchanges_AreTopics_TheirBoundQueuesSubscriptions_AndASubjectRoutesASend()
    {
        const string vhost = "it-exchanges";
        await CreateVhostAsync(vhost);
        await brokers.Management.CreateExchangeAsync(vhost, "orders", new ExchangeInfo("topic"), Ct);
        await DeclareAsync("all-orders", vhost: vhost);
        await DeclareAsync("created", vhost: vhost);
        await brokers.Management.CreateQueueBindingAsync(vhost, "orders", "all-orders", new BindingInfo("order.*"), Ct);
        await brokers.Management.CreateQueueBindingAsync(vhost, "orders", "created", new BindingInfo("order.created"), Ct);
        await brokers.Management.CreateQueueBindingAsync(vhost, "orders", "created", new BindingInfo("order.new"), Ct);
        await using var broker = brokers.OpenRabbitMq(vhost);
        var topics = broker.ShouldBeAssignableTo<IHasTopics>().ShouldNotBeNull().Topics;

        await broker.Messages.SendAsync("orders", [Outgoing("order.created"), Outgoing("order.paid")], Ct).LastAsync(Ct);

        var topic = (await topics.GetTopicsAsync(Ct).ToListAsync(Ct)).ShouldHaveSingleItem();
        (topic.Name, topic.SubscriptionCount, topic.Properties.Single().Value).ShouldBe(("orders", 2, "topic"));
        (await PeekAsync(broker, new MessageSource.Subscription("orders", "all-orders"))).Select(m => m.Subject).ShouldBe(["order.created", "order.paid"]);
        var created = await PeekAsync(broker, new MessageSource.Subscription("orders", "created"));
        created.ShouldHaveSingleItem().Subject.ShouldBe("order.created");
        await Eventually(async () => await topics.GetSubscriptionsAsync("orders", Ct).ToListAsync(Ct) is var subscriptions
            && subscriptions.OrderBy(s => s.Name).Select(s => (s.Name, s.ActiveMessageCount, s.Properties.Single().Value))
                .SequenceEqual([("all-orders", 2L, "order.*"), ("created", 1L, "order.created, order.new")]));
        (await topics.GetAllSubscriptionsAsync(Ct).CountAsync(Ct)).ShouldBe(2);

        // A copy goes to the exchange with the key it was published with, so every queue bound to that key gets one.
        await broker.Messages.SendCopiesAsync(new MessageSource.Subscription("orders", "created"), created, Ct).LastAsync(Ct);
        (await PeekAsync(broker, "all-orders")).Count.ShouldBe(3);
        (await PeekAsync(broker, "created")).Count.ShouldBe(2);

        var deletion = broker.ShouldBeAssignableTo<IHasDeletion>().ShouldNotBeNull().Deletion;
        await deletion.DeleteSubscriptionAsync("orders", "created", Ct);
        (await topics.GetSubscriptionsAsync("orders", Ct).Select(s => s.Name).ToListAsync(Ct)).ShouldBe(["all-orders"]);
        (await broker.Queues.GetQueuesAsync(Ct).Select(q => q.Name).ToListAsync(Ct)).ShouldContain("created");
        await deletion.DeleteTopicAsync("orders", Ct);
        (await topics.GetTopicsAsync(Ct).ToListAsync(Ct)).ShouldBeEmpty();
        await Should.ThrowAsync<InvalidOperationException>(() => broker.Messages.SendAsync("orders", [Outgoing("order.created")], Ct).LastAsync(Ct).AsTask());
    }

    private static OutgoingMessage Outgoing(string subject) => new() { Body = System.Text.Encoding.UTF8.GetBytes(subject), Subject = subject };

    private static MessageSource.Queue Queue(string name) => new(name);

    private static MessageSource.Queue DeadLetters(string queue) => new(queue, IsDlq: true);

    private static Task SendAsync(IBroker broker, string queue, params string[] bodies) =>
        broker.Messages.SendAsync(queue, [.. bodies.Select(b => new OutgoingMessage { Body = System.Text.Encoding.UTF8.GetBytes(b) })], Ct).LastAsync(Ct).AsTask();

    private static Task<IReadOnlyList<MessageInfo>> PeekAsync(IBroker broker, string queue, int count = 100) => PeekAsync(broker, Queue(queue), count);

    private static async Task<IReadOnlyList<MessageInfo>> PeekAsync(IBroker broker, MessageSource source, int count = 100) =>
        [.. (await broker.ShouldBeAssignableTo<IHasPeek>().ShouldNotBeNull().Peek.PeekAsync(source, count, Ct).ToListAsync(Ct)).SelectMany(p => p)];

    private static async Task<IReadOnlyList<MessageInfo>> ReceiveAllAsync(IBroker broker, string queue) =>
        [.. (await broker.Messages.ReceiveAndDeleteAsync(Queue(queue), 100, Ct).ToListAsync(Ct)).SelectMany(p => p)];

    private async Task CreateVhostAsync(string vhost)
    {
        await brokers.Management.CreateVhostAsync(vhost, Ct);
        await brokers.Management.CreatePermissionAsync(vhost, brokers.RabbitMq.User, new PermissionInfo(), Ct);
    }

    // orders dead-letters through the direct exchange dlx to orders.dlq; payments has no dead-letter exchange.
    private async Task CreateDeadLetteringAsync(string vhost)
    {
        await CreateVhostAsync(vhost);
        await brokers.Management.CreateExchangeAsync(vhost, "dlx", new ExchangeInfo("direct"), Ct);
        await DeclareAsync("orders.dlq", vhost: vhost);
        await brokers.Management.CreateQueueBindingAsync(vhost, "dlx", "orders.dlq", new BindingInfo("orders.dlq"), Ct);
        await DeclareAsync("orders", arguments: new() { ["x-dead-letter-exchange"] = "dlx", ["x-dead-letter-routing-key"] = "orders.dlq" }, vhost: vhost);
        await DeclareAsync("payments", vhost: vhost);
    }

    // Connections show in the management API a moment after they open.
    private async Task CloseConnectionsAsync(string vhost)
    {
        IReadOnlyList<Connection> connections = [];
        await Eventually(async () => (connections = await brokers.Management.GetConnectionsAsync(vhost, Ct)).Count > 0);
        foreach (var connection in connections)
            await brokers.Management.CloseConnectionAsync(connection.Name, Ct);
    }

    private async Task DeclareAsync(string queue, string type = "quorum", Dictionary<string, object?>? arguments = null, string vhost = "/")
    {
        var options = brokers.RabbitMq;
        await using var connection = await new ConnectionFactory { Uri = options.Amqp, VirtualHost = vhost, UserName = options.User, Password = options.Password }
            .CreateConnectionAsync(Ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: Ct);
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>(arguments ?? []) { ["x-queue-type"] = type }, cancellationToken: Ct);
    }

    private static async Task Eventually(Func<Task<bool>> condition, Func<string>? seen = null)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"The condition did not hold within 30 s. {seen?.Invoke()}");
            await Task.Delay(500, Ct);
        }
    }
}
