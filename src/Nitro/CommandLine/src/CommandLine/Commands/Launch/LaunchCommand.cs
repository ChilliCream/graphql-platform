using ChilliCream.Nitro.CommandLine.Helpers;
using ChilliCream.Nitro.CommandLine.Services.Sessions;

namespace ChilliCream.Nitro.CommandLine.Commands.Launch;

internal sealed class LaunchCommand : Command
{
    public LaunchCommand() : base("launch")
    {
        Description = "Launch Nitro in your default browser.";

        this.AddExamples("launch");

        this.SetActionWithExceptionHandling(ExecuteAsync);
    }

    private static Task<int> ExecuteAsync(
        ICommandServices services,
        ParseResult parseResult,
        CancellationToken cancellationToken)
    {
        var console = services.GetRequiredService<INitroConsole>();
        var sessionService = services.GetRequiredService<ISessionService>();
        var browser = services.GetRequiredService<IBrowserLauncher>();

        var url = ResolveUrl(sessionService.Session);

        if (!browser.TryOpen(url))
        {
            throw new ExitException($"Could not open a browser at '{url.EscapeMarkup()}'.");
        }

        console.OkLine($"[link={url.EscapeMarkup()}]Nitro[/] is launched!");

        return Task.FromResult(ExitCodes.Success);
    }

    private static string ResolveUrl(Session? session)
    {
        if (session is null)
        {
            return Constants.NitroWebUrl;
        }

        var defaultApiUrl = Constants.ApiUrl["https://".Length..];

        if (session.ApiUrl == defaultApiUrl || session.ApiUrl == Constants.ApiUrl)
        {
            return Constants.NitroWebUrl;
        }

        var baseUrl = session.ApiUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || session.ApiUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            ? session.ApiUrl
            : $"https://{session.ApiUrl}";

        return $"{baseUrl.TrimEnd('/')}/ui";
    }
}
