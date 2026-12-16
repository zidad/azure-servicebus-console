using System.Runtime.CompilerServices;
using EasyNetQ.Management.Client;
using Microsoft.Extensions.Logging;

namespace ServiceBusConsole.RabbitMQ;

/// <summary>The configured server, its virtual hosts as its brokers.</summary>
internal sealed class ServerCatalog(RabbitMqOptions options, IManagementClient management, ILogger<ServerCatalog> logger) : IConnectionCatalog
{
    private ConnectionInfo Server { get; } = new(options.Management.Authority, options.Management.AbsoluteUri);

    public IReadOnlyList<ConnectionInfo> KnownConnections => [Server];

    public IAsyncEnumerable<ConnectionInfo> GetConnectionsAsync(CancellationToken ct = default) => KnownConnections.ToAsyncEnumerable();

    public Task<string?> GetCurrentConnectionIdAsync(CancellationToken ct = default) => Task.FromResult(Server.Id);

    public IAsyncEnumerable<bool> HasBrokersAsync(string connectionId, CancellationToken ct = default) =>
        new[] { connectionId == Server.Id }.ToAsyncEnumerable();

    public async IAsyncEnumerable<BrokerInfo> GetBrokersAsync(string connectionId, [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (connectionId != Server.Id) yield break;
        logger.LogInformation("Listing virtual hosts on {Server}", options.Management);
        foreach (var vhost in await RabbitMqErrors.Management(options, () => management.GetVhostsAsync(cancellationToken: ct)))
            yield return Vhost(vhost);
    }

    private BrokerInfo Vhost(EasyNetQ.Management.Client.Model.Vhost vhost) => new()
    {
        Name = vhost.Name,
        Address = $"{options.Management.Authority}/{Uri.EscapeDataString(vhost.Name)}",
        Properties = RabbitMqProperties.Of(vhost),
    };
}
