namespace ServiceBusConsole.Tests;

/// <summary>Connections a transport knows without a request: Service Bus's emulator, RabbitMQ's configured server.</summary>
public sealed class KnownConnectionTests
{
    private static readonly ConnectionInfo Server = new("localhost:15672", "http://localhost:15672/");

    [Test]
    public async Task KnownConnections_ComeFirst_AndAreNotListedTwice()
    {
        var catalog = new FakeConnectionCatalog { KnownConnections = [Server] };
        catalog.Connections.AddRange([new ConnectionInfo("Other", "other"), Server]);

        var lists = await catalog.ListConnectionsAsync(Ct).ToListAsync(Ct);

        lists[0].ShouldBe([Server]);
        lists[^1].ShouldBe([Server, new ConnectionInfo("Other", "other")]);
    }

    [Test]
    public async Task ACommand_FindsAKnownConnection_WithoutListing()
    {
        var catalog = new FakeConnectionCatalog { KnownConnections = [Server] };
        catalog.Brokers.Add(new BrokerInfo { Name = "/", Address = "localhost:15672/%2F" });

        var (connection, broker) = await new BrokerTarget("localhost:15672").ResolveAsync(catalog, Ct);

        connection.ShouldBe(Server);
        broker.Name.ShouldBe("/");
    }
}
