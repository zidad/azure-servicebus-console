using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ServiceBusConsole.CommandLine;

/// <summary>Opens the terminal UI, the default command.</summary>
public static class RunCommand
{
    public static async Task<bool> ExecuteAsync(RunInput input)
    {
        if (input is { Connection: null, Broker: not null })
        {
            InvalidUsage(CommandLineStrings.FormatRunCommand_Needs(Terms.BrokerOption, Terms.ConnectionOption, HelpRun(input)));
            return false;
        }
        if (input is { Broker: null, Open: not null })
        {
            InvalidUsage(CommandLineStrings.FormatRunCommand_Needs("--open", Terms.BrokerOption, HelpRun(input)));
            return false;
        }

        var host = input.HostBuilder.Build();
        var theme = input.ThemeSetting(host.Services.GetRequiredService<IConfiguration>());
        if (Palette.For(theme, Environment.GetEnvironmentVariable("COLORFGBG")) is not { } palette)
        {
            InvalidUsage(CommandLineStrings.FormatRunCommand_InvalidTheme(Markup.Escape(theme ?? ""), ConfigKeys.Theme.Key));
            host.Dispose();
            return false;
        }
        Theme.Use(palette);
        try
        {
            // The transport reads its settings as its services are built: an invalid one is a usage error before the UI starts.
            host.Services.GetRequiredService<IConnectionCatalog>();
        }
        catch (CommandFailure failure)
        {
            InvalidUsage(Markup.Escape(failure.Message));
            host.Dispose();
            return false;
        }

        host.Services.GetRequiredService<NavigationState>().Startup = input.StartupTarget;
        await host.Services.GetRequiredService<MetricsVisibility>().LoadAsync();
        await host.Services.GetRequiredService<MetricsRange>().LoadAsync();
        await host.RunAsync();
        return true;
    }

    private static string HelpRun(RunInput input) => $"[italic]{input.App.Name} help run[/]";

    private static void InvalidUsage(string markup) =>
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(CommandLineStrings.RunCommand_InvalidUsage)}[/] {markup}");
}
