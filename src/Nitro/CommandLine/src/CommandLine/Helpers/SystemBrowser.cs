using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Duende.IdentityModel.OidcClient.Browser;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace ChilliCream.Nitro.CommandLine.Helpers;

internal class SystemBrowser(
    string identityUrl,
    IBrowserLauncher browserLauncher,
    Action<string, bool> onAuthorizationUrl,
    int? port = null,
    string? path = null) : IBrowser
{
    public int Port { get; } = port ?? GetRandomUnusedPort();

    public string Host => $"http://localhost:{Port}";

    public async Task<BrowserResult> InvokeAsync(
        BrowserOptions options,
        CancellationToken cancellationToken = default)
    {
        await using var listener = new LoopbackHttpListener(Port, identityUrl, path);

        var browserOpened = browserLauncher.TryOpen(options.StartUrl);
        onAuthorizationUrl(options.StartUrl, browserOpened);

        try
        {
            var result = await listener.WaitForCallbackAsync(cancellationToken: cancellationToken);

            if (string.IsNullOrWhiteSpace(result))
            {
                return new BrowserResult
                {
                    ResultType = BrowserResultType.UnknownError,
                    Error = "Empty response."
                };
            }

            return new BrowserResult { Response = result, ResultType = BrowserResultType.Success };
        }
        catch (TaskCanceledException ex)
        {
            return new BrowserResult { ResultType = BrowserResultType.Timeout, Error = ex.Message };
        }
        catch (Exception ex)
        {
            return new BrowserResult
            {
                ResultType = BrowserResultType.UnknownError,
                Error = ex.Message
            };
        }
    }

    public static bool TryOpen(string url)
    {
        try
        {
            using var process = Process.Start(url);
            return process is not null;
        }
        catch
        {
            // hack because of this: https://github.com/dotnet/corefx/issues/10361
            try
            {
                ProcessStartInfo? startInfo = null;

                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    url = url.Replace("&", "^&");
                    startInfo = new ProcessStartInfo("cmd", $"/c start {url}") { CreateNoWindow = true };
                }
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    startInfo = new ProcessStartInfo("xdg-open", url);
                }
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                {
                    startInfo = new ProcessStartInfo("open", url);
                }

                if (startInfo is null)
                {
                    return false;
                }

                using var process = Process.Start(startInfo);

                if (process is null)
                {
                    return false;
                }

                // A fast non-zero exit means the opener could not hand the URL to a browser.
                return !process.WaitForExit(2000) || process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }
    }

    private static int GetRandomUnusedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

file sealed class LoopbackHttpListener : IAsyncDisposable
{
    private const int DefaultTimeout = 60 * 10; // 10 mins (in seconds)

    private readonly WebApplication _app;
    private readonly string _identityUrl;
    private readonly TaskCompletionSource<string> _source = new();

    public LoopbackHttpListener(int port, string identityUrl, string? path = null)
    {
        _identityUrl = identityUrl.TrimEnd('/');

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore();
        builder.WebHost.UseUrls(new UriBuilder("http", "localhost", port, path).ToString());

        _app = builder.Build();
        _app.Run(Execute);
        _app.Start();
    }

    public async ValueTask DisposeAsync()
    {
        await Task.Delay(500);
        if (!_source.Task.IsCompleted)
        {
            _source.SetCanceled();
        }

        _source.Task.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private async Task Execute(HttpContext ctx)
    {
        switch (ctx.Request.Method)
        {
            case "GET":
                await SetResultAsync(ctx.Request.QueryString.Value!, ctx);
                break;

            case "POST" when !ctx.Request.ContentType!
                .Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase):

                ctx.Response.StatusCode = 415;

                break;

            case "POST":
            {
                using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
                var body = await sr.ReadToEndAsync();
                await SetResultAsync(body, ctx);

                break;
            }

            default:
                ctx.Response.StatusCode = 405;
                break;
        }
    }

    private async Task SetResultAsync(string value, HttpContext ctx)
    {
        try
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = $"{_identityUrl}/Account/Close";
            await ctx.Response.Body.FlushAsync();

            _source.TrySetResult(value);
        }
        catch (Exception)
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = $"{_identityUrl}/home/error?errorId=NitroClientError";
            await ctx.Response.Body.FlushAsync();
        }
    }

    public Task<string> WaitForCallbackAsync(
        int timeoutInSeconds = DefaultTimeout,
        CancellationToken cancellationToken = default)
        => _source.Task.WaitAsync(TimeSpan.FromSeconds(timeoutInSeconds), cancellationToken);
}
