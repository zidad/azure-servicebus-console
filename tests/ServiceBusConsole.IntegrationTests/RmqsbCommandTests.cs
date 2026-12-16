using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RabbitMQ.Client;
using ServiceBusConsole.CommandLine;
using ServiceBusConsole.Configuration;
using ServiceBusConsole.PluginHost;
using ServiceBusConsole.RabbitMQ;

namespace ServiceBusConsole.IntegrationTests;

/// <summary>rmqsb's commands on the real broker, with RabbitMQ's words for the levels: <c>--server</c>, <c>--vhost</c>.</summary>
[ClassDataSource<Brokers>(Shared = SharedType.PerTestSession)]
public sealed class RmqsbCommandTests(Brokers brokers)
{
    private const string Vhost = "it-cli";

    private sealed record Run(int ExitCode, string Out, string Error)
    {
        public JsonNode Json => JsonNode.Parse(Out).ShouldNotBeNull();
    }

    [Before(Test)]
    public void RequireBrokers() =>
        Skip.Unless(Brokers.Enabled, $"Needs Docker: set {Brokers.EnableVariable}=1 to run the RabbitMQ tests.");

    [Test]
    public async Task List_ShowsTheVirtualHostsQueues_WithTheirCounts()
    {
        await SetUpAsync("cli-list", "one", "two");

        await Eventually(async () => await RunAsync("list", "-s", Server, "-v", Vhost, "--json") is { ExitCode: ExitCodes.Ok } run
            && run.Json.AsArray().Any(q => q?["path"]?.GetValue<string>() == "cli-list" && q["active"]?.GetValue<long>() == 2));
    }

    [Test]
    public async Task Peek_PrintsTheMessages_AndLeavesThemQueued()
    {
        await SetUpAsync("cli-peek", "{\"id\":1}");

        var first = await RunAsync("peek", "cli-peek", "-s", Server, "-v", Vhost, "--json");
        var again = await RunAsync("peek", "cli-peek", "-s", Server, "-v", Vhost, "--json");

        first.ExitCode.ShouldBe(ExitCodes.Ok, first.Error);
        first.Json.AsArray().ShouldHaveSingleItem()!["body"]!.ToJsonString().ShouldContain("\"id\":1");
        again.Json.AsArray().Count.ShouldBe(1);
    }

    [Test]
    public async Task AnUnknownVirtualHost_IsNotFound()
    {
        (await RunAsync("list", "-s", Server, "-v", "it-nothing-here")).ExitCode.ShouldBe(ExitCodes.NotFound);
    }

    private string Server => brokers.RabbitMq.Management.Authority;

    private async Task<Run> RunAsync(params string[] args)
    {
        await using var output = new StringWriter();
        await using var error = new StringWriter();
        await using var services = Brokers.RabbitMqWith(brokers.RabbitMq);
        var transport = new BrokerTransport(RabbitMqTerms.Terms, [], (_, _) => { });
        var commands = new AppCommands(Host.CreateDefaultBuilder(), new AppIdentity("rmqsb", "RabbitMQ CLI and terminal UI"), PluginCatalog.Empty, transport,
            services: () => new CommandServices(
                services.GetRequiredService<IConnectionCatalog>(), services.GetRequiredService<IBrokerOpener>(), new ConfigurationBuilder().Build())
            {
                Out = output, Error = error,
            });
        var exitCode = await commands.Root.Parse(args).InvokeAsync(cancellationToken: Ct);
        return new(exitCode, output.ToString(), error.ToString());
    }

    private async Task SetUpAsync(string queue, params string[] bodies)
    {
        await brokers.Management.CreateVhostAsync(Vhost, Ct);
        await brokers.Management.CreatePermissionAsync(Vhost, brokers.RabbitMq.User, new(), Ct);
        var options = brokers.RabbitMq;
        await using var connection = await new ConnectionFactory { Uri = options.Amqp, VirtualHost = Vhost, UserName = options.User, Password = options.Password }
            .CreateConnectionAsync(Ct);
        await using var channel = await connection.CreateChannelAsync(new CreateChannelOptions(true, true), Ct);
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, cancellationToken: Ct);
        await channel.QueuePurgeAsync(queue, Ct);
        foreach (var body in bodies)
            await channel.BasicPublishAsync("", queue, System.Text.Encoding.UTF8.GetBytes(body), Ct);
    }

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("The condition did not hold within 30 s.");
            await Task.Delay(500, Ct);
        }
    }
}
