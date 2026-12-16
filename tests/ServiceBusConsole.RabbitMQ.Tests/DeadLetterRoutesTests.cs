namespace ServiceBusConsole.RabbitMQ.Tests;

public sealed class DeadLetterRoutesTests
{
    private static readonly Dictionary<string, string> Exchanges = new()
    {
        ["dlx"] = "direct", ["errors"] = "topic", ["all-errors"] = "fanout", ["by-header"] = "headers",
    };

    private static DeadLetterRoutes Resolve(params QueueRoute[] queues) => DeadLetterRoutes.Resolve(
        [.. queues, new("orders.dlq", null, null), new("payments.dlq", null, null), new("shared.dlq", null, null)],
        Exchanges,
        [
            new("dlx", "orders.dlq", "orders.dlq"), new("dlx", "payments.dlq", "payments.dlq"),
            new("errors", "orders.dlq", "orders.#"), new("all-errors", "shared.dlq", ""), new("by-header", "shared.dlq", ""),
        ]);

    [Test]
    public void ADirectExchange_RoutesByTheDeadLetterRoutingKey()
    {
        var routes = Resolve(new("orders", "dlx", "orders.dlq"), new("payments", "dlx", "payments.dlq"));

        routes.DeadLetterQueueOf("orders").ShouldBe("orders.dlq");
        routes.DeadLetterQueueOf("payments").ShouldBe("payments.dlq");
        routes.IsDeadLetterQueue("orders.dlq").ShouldBeTrue();
        routes.IsDeadLetterQueue("orders").ShouldBeFalse();
    }

    [Test]
    public void TheDefaultExchange_RoutesToTheQueueNamedByTheKey()
    {
        var routes = Resolve(new("orders", "", "orders.dlq"), new("payments", "", "nowhere"));

        routes.DeadLetterQueueOf("orders").ShouldBe("orders.dlq");
        routes.DeadLetterQueueOf("payments").ShouldBeNull();
    }

    [Test]
    [Arguments("orders", "orders.dlq")]
    [Arguments("orders.eu.created", "orders.dlq")]
    [Arguments("payments.created", null)]
    public void ATopicExchange_MatchesWordsAndHashes(string key, string? deadLetters) =>
        Resolve(new QueueRoute("orders", "errors", key)).DeadLetterQueueOf("orders").ShouldBe(deadLetters);

    [Test]
    public void WithoutAKey_AMessageKeepsItsOwn_WhichForAQueuesMessagesIsItsName() =>
        DeadLetterRoutes.Resolve([new("payments", "dlx", null), new("payments-dead", null, null)], Exchanges, [new("dlx", "payments-dead", "payments")])
            .DeadLetterQueueOf("payments").ShouldBe("payments-dead");

    [Test]
    public void ADeadLetterQueueServingSeveralQueues_StaysAQueueOfItsOwn()
    {
        var routes = Resolve(new("orders", "all-errors", null), new("payments", "all-errors", null), new("refunds", "by-header", null));

        routes.DeadLetterQueueOf("orders").ShouldBeNull();
        routes.DeadLetterQueueOf("refunds").ShouldBeNull();
        routes.IsDeadLetterQueue("shared.dlq").ShouldBeFalse();
    }

    [Test]
    public void AQueueWithoutADeadLetterExchange_HasNone() =>
        Resolve(new QueueRoute("orders", null, null)).DeadLetterQueueOf("orders").ShouldBeNull();

    [Test]
    public void AQueueDeadLetteringToItself_HasNone() =>
        DeadLetterRoutes.Resolve([new("loop", "", "loop")], Exchanges, []).DeadLetterQueueOf("loop").ShouldBeNull();
}
