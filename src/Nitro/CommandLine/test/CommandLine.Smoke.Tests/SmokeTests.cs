using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Runtime.Versioning;
using CliWrap;
using CliWrap.Buffered;

namespace ChilliCream.Nitro.CommandLine.Smoke.Tests;

public sealed class SmokeTests
{
    private static readonly string s_projectPath = ResolveProjectPath();
    private static readonly string s_targetFramework = ResolveTargetFramework();
    private static readonly string s_configuration = ResolveConfiguration();

    [Fact]
    public async Task Version_Flag_Prints_Version()
    {
        // act
        var result = await RunNitroAsync("--version");

        // assert
        Assert.Equal(0, result.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(result.StandardOutput));
    }

    [Fact]
    public async Task Help_Flag_Mentions_Nitro()
    {
        // act
        var result = await RunNitroAsync("--help");

        // assert
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("nitro", result.StandardOutput, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Skills_Help_Lists_Skills_Commands()
    {
        // act
        var result = await RunNitroAsync("skills --help");

        // assert
        Assert.Equal(0, result.ExitCode);
        var normalizedOutput = result.StandardOutput.Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("Usage:\n  nitro skills [command] [options]", normalizedOutput, StringComparison.Ordinal);
        Assert.Contains("add <source>", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("Manage AI agent skills", result.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Task_Init_Creates_Workspace_In_Fresh_Directory()
    {
        // arrange
        var tempDir = CreateTempDirectory();
        try
        {
            // act
            var result = await RunNitroAsync("agent init", workingDirectory: tempDir);

            // assert
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Initialized agent workspace", result.StandardOutput);
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task Task_List_Succeeds_After_Init()
    {
        // arrange
        var tempDir = CreateTempDirectory();
        try
        {
            var initResult = await RunNitroAsync("agent init", workingDirectory: tempDir);
            Assert.Equal(0, initResult.ExitCode);

            // act
            var result = await RunNitroAsync("agent tasks list", workingDirectory: tempDir);

            // assert
            Assert.Equal(0, result.ExitCode);
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task Mail_Init_Register_Send_Inbox_Round_Trips()
    {
        // arrange: a fresh mail workspace and one actor, minted by `agent
        // login` the way a harness without a session-start hook does, then
        // self-addressed so the round trip needs no second agent. Runs
        // against the real published-DI binary in a fresh temp directory
        // (CliWrap pattern of Task_Init_Creates_Workspace_In_Fresh_Directory).
        var tempDir = CreateTempDirectory();
        try
        {
            var initResult = await RunNitroAsync("agent init", workingDirectory: tempDir);
            Assert.Equal(0, initResult.ExitCode);
            Assert.Contains("Initialized agent workspace", initResult.StandardOutput);

            var loginResult = await RunNitroAsync(
                "agent login --output json", workingDirectory: tempDir);
            Assert.Equal(0, loginResult.ExitCode);
            var actor = JsonDocument.Parse(loginResult.StandardOutput)
                .RootElement.GetProperty("actor").GetString()!;

            var registerResult = await RunNitroAsync(
                $"agent register --actor {actor}", workingDirectory: tempDir);
            Assert.Equal(0, registerResult.ExitCode);
            Assert.Contains($"Actor '{actor}'", registerResult.StandardOutput);

            var sendResult = await RunNitroAsync(
                $"agent mail send --to {actor} --subject Smoke-round-trip --body Round-trip-ok "
                + $"--actor {actor}",
                workingDirectory: tempDir);
            Assert.Equal(0, sendResult.ExitCode);
            Assert.Contains("Sent '", sendResult.StandardOutput);

            // act
            var inboxResult = await RunNitroAsync(
                $"agent mail inbox --actor {actor}", workingDirectory: tempDir);

            // assert
            Assert.Equal(0, inboxResult.ExitCode);
            Assert.Contains("Smoke-round-trip", inboxResult.StandardOutput);
            Assert.Contains("1 message(s)", inboxResult.StandardOutput);
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    private static async Task<BufferedCommandResult> RunNitroAsync(string arguments, string? workingDirectory = null)
    {
        // Run the already-built CLI in the SAME configuration these tests were
        // built in. 'dotnet run --no-build' defaults to Debug, so without this
        // a Release test run (e.g. CI) would point at a Debug build that does
        // not exist and every smoke test would fail with exit code 1.
        var args = new[]
        {
            "run",
            "--project",
            s_projectPath,
            "-c",
            s_configuration,
            "--framework",
            s_targetFramework,
            "--no-build",
            "--"
        }.Concat(SplitArguments(arguments));

        var command = Cli.Wrap("dotnet")
            .WithArguments(args)
            .WithValidation(CommandResultValidation.None);

        if (workingDirectory is not null)
        {
            command = command.WithWorkingDirectory(workingDirectory);
        }

        return await command.ExecuteBufferedAsync(TestContext.Current.CancellationToken);
    }

    private static string ResolveConfiguration()
    {
        var configured = Environment.GetEnvironmentVariable("NITRO_SMOKE_TEST_CONFIGURATION");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim();
        }

#if DEBUG
        return "Debug";
#else
        return "Release";
#endif
    }

    private static string ResolveTargetFramework()
    {
        var configuredFramework = Environment.GetEnvironmentVariable("NITRO_SMOKE_TEST_TFM");
        if (!string.IsNullOrWhiteSpace(configuredFramework))
        {
            return configuredFramework.Trim();
        }

        var frameworkName =
            typeof(SmokeTests).Assembly.GetCustomAttributes(typeof(TargetFrameworkAttribute), inherit: false)
                .OfType<TargetFrameworkAttribute>()
                .Single()
                .FrameworkName;

        const string versionPrefix = ".NETCoreApp,Version=v";
        if (!frameworkName.StartsWith(versionPrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Unsupported target framework '{frameworkName}'.");
        }

        return "net" + frameworkName[versionPrefix.Length..];
    }

    private static IEnumerable<string> SplitArguments(string arguments)
    {
        return arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static string CreateTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nitro-smoke-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }

    private static string ResolveProjectPath([CallerFilePath] string? sourceFilePath = null)
    {
        var dir =
            Path.GetDirectoryName(sourceFilePath)
            ?? throw new InvalidOperationException("Unable to resolve smoke test source directory.");
        return Path.GetFullPath(Path.Combine(dir, "..", "..", "src", "CommandLine", "Nitro.CommandLine.csproj"));
    }
}
