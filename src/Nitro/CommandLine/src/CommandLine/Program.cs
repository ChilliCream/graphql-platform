using ChilliCream.Nitro.Client;
using ChilliCream.Nitro.CommandLine.Helpers;
using ChilliCream.Nitro.CommandLine.Services;
using Skills.Commands;
using Skills.Extensions;

namespace ChilliCream.Nitro.CommandLine;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var cts = new CancellationTokenSource();

        Console.CancelKeyPress += (sender, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var services = new ServiceCollection();

        services.AddNitroServices();
        services.AddSkillsServices("nitro skills");

        services.AddSingleton<NitroClientContext>();
        services.AddSingleton<INitroClientContextProvider>(sp => sp.GetRequiredService<NitroClientContext>());
        services.AddNitroClients();

        var outConsole = AnsiConsole.Console;
        var errorConsole = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(Console.Error)
        });

        // When output is not a terminal (CI, pipes), Spectre.Console defaults
        // to 80 chars width. Use a wide width so the consumer handles wrapping.
        if (Console.IsOutputRedirected)
        {
            outConsole.Profile.Width = Constants.DefaultPrintWidth;
        }

        if (Console.IsErrorRedirected)
        {
            errorConsole.Profile.Width = Constants.DefaultPrintWidth;
        }

        services
            .AddSingleton<INitroConsole>(_ =>
                new NitroConsole(
                    outConsole,
                    errorConsole,
                    new ActivitySinkFactory()));

        await using var provider = services.BuildServiceProvider();

        var rootCommand = new NitroRootCommand();
        rootCommand.Subcommands.Add(new SkillsCommand(provider));

        return await rootCommand.ExecuteAsync(args, provider, null, cts.Token);
    }
}
