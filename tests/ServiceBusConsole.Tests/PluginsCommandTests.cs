using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace ServiceBusConsole.Tests;

public sealed class PluginsCommandTests
{
    private readonly StringWriter _out = new();

    private static PluginCatalog Catalog => new(
    [
        new FakePlugin(),
        new FakePlugin { Id = "other", Name = "Other", Description = "Another one", Settings = [] },
        new FakePlugin { Id = "tool", Name = "Tool", Description = "Runs a tool", Settings = [], Missing = (_, _) => "tool not found" },
    ]);

    private string[] Run(PluginCatalog catalog, params (string Key, string? Value)[] settings)
    {
        var input = new AppCommands(Host.CreateDefaultBuilder(), TestApp.Identity, catalog, TestTerms.Transport).Bind("plugins").ShouldBeOfType<PluginsInput>();
        input.Catalog.ShouldBeSameAs(catalog);
        PluginsCommand.Execute(input with
        {
            Configuration = new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, s.Value))).Build(),
            Out = _out,
        }).ShouldBeTrue();
        return _out.ToString().Split(Environment.NewLine);
    }

    [Test]
    public void Plugins_HasItsOwnHelp()
    {
        var (output, exitCode) = CommandLineTests.Invoke("help", "plugins");

        exitCode.ShouldBe(0);
        output.ShouldContain("azsb plugins");
    }

    [Test]
    public void Plugins_ListsEachWithItsStateAndSettings_SecretsMasked()
    {
        var lines = Run(Catalog, ("plugins:fake:token", "s3cret"), ("plugins:other:enabled", "false"));

        lines.ShouldBe(
        [
            "fake  Fake  enabled",
            "  Does fake things with messages",
            "  plugins.fake.enabled=  (default: auto; Turns the Fake plugin on or off; auto: on when what it needs is found)",
            "  plugins.fake.repo=  (default: zidad/example; Repository to file issues in)",
            "  plugins.fake.token=********  (default: none; API token)",
            "",
            "other  Other  disabled",
            "  Another one",
            "  plugins.other.enabled=false  (default: auto; Turns the Other plugin on or off; auto: on when what it needs is found)",
            "",
            "tool  Tool  disabled (tool not found)",
            "  Runs a tool",
            "  plugins.tool.enabled=  (default: auto; Turns the Tool plugin on or off; auto: on when what it needs is found)",
            "",
        ]);
    }

    [Test]
    public void NoPlugins_SaysSo() => Run(PluginCatalog.Empty).ShouldBe(["No plugins installed.", ""]);

    [Test]
    public void Config_KnowsThePluginsKeys_AndMasksSecretsInList()
    {
        var directory = Path.Combine(Path.GetTempPath(), "azsb-tests", Guid.NewGuid().ToString("N"));
        var file = new ConfigFile(Path.Combine(directory, "config.json"));
        file.Set("plugins.fake.token", "s3cret");
        file.Set("plugins.fake.repo", "acme/orders");
        var input = new AppCommands(Host.CreateDefaultBuilder(), TestApp.Identity, Catalog, TestTerms.Transport).Bind("config", "list").ShouldBeOfType<ConfigInput>() with { File = file, Out = _out };

        input.Keys.Select(k => k.Key).ShouldContain("plugins.fake.token");
        input.Keys.Select(k => k.Key).ShouldContain(ConfigKeys.Theme.Key);
        ConfigCommand.Execute(input).ShouldBeTrue();
        _out.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).ShouldBe(["plugins.fake.repo=acme/orders", "plugins.fake.token=********"]);
        Directory.Delete(directory, recursive: true);
    }
}
