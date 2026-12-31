using System.Diagnostics;
using System.Security;
using System.Text.Json;

namespace Foam.Analyzers.Tests;

public sealed class SarifTests
{
    [Fact]
    public async Task Build_Should_ReportPropertiesAndRelatedLocations_When_StepsFormACycle()
    {
        // arrange
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        var token = timeout.Token;
        var work = Directory.CreateTempSubdirectory("foam-sarif-");
        var project = Path.Combine(work.FullName, "Cycle.csproj");
        var source = Path.Combine(work.FullName, "Cycle.cs");
        var log = Path.Combine(work.FullName, "result.sarif");
        try
        {
            await File.WriteAllTextAsync(project, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <NuGetAudit>false</NuGetAudit>
                    <ErrorLog>$(MSBuildProjectDirectory)/result.sarif%2Cversion=2.1</ErrorLog>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="Foam" HintPath="{SecurityElement.Escape(typeof(StepAttribute).Assembly.Location)}" />
                    <Analyzer Include="{SecurityElement.Escape(typeof(FoamGenerator).Assembly.Location)}" />
                  </ItemGroup>
                </Project>
                """, token);
            await File.WriteAllTextAsync(source, """
                using Foam;
                namespace Demo;
                public static partial class S
                {
                    [Step] internal partial record A { private IStep<int> Execute() => S.B(); }
                    [Step] internal partial record B { private IStep<int> Execute() => S.A(); }
                }
                """, token);
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = AppContext.BaseDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                ArgumentList = { "build", project, "--tl:off", "-v:q" }
            };

            // act
            using var process = Process.Start(start)!;
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(token);
                var stderr = process.StandardError.ReadToEndAsync(token);
                await process.WaitForExitAsync(token);
                var output = await stdout + await stderr;

                // assert
                Assert.Equal(1, process.ExitCode);
                Assert.True(File.Exists(log), output);
                using var sarif = JsonDocument.Parse(await File.ReadAllTextAsync(log, token));
                Assert.Equal("2.1.0", sarif.RootElement.GetProperty("version").GetString());
                var run = Assert.Single(sarif.RootElement.GetProperty("runs").EnumerateArray());
                var diagnostic = Assert.Single(
                    run.GetProperty("results").EnumerateArray(),
                    result =>
                        result.GetProperty("ruleId").GetString() == "FOAM203" && StartLine(result, "locations") == 5);
                Assert.StartsWith(
                    "'Demo.S.A' never returns. Every path calls 'Demo.S.A → Demo.S.B → Demo.S.A' again.",
                    diagnostic.GetProperty("message").GetProperty("text").GetString(),
                    StringComparison.Ordinal);
                var properties = diagnostic.GetProperty("properties").GetProperty("customProperties");
                Assert.Equal("docs/diagnostics/foam203.md", properties.GetProperty("foam.docs").GetString());
                Assert.Equal("Demo.S.A", properties.GetProperty("foam.step").GetString());
                Assert.Equal(
                    [5, 6],
                    diagnostic
                        .GetProperty("relatedLocations")
                        .EnumerateArray()
                        .Select(location =>
                            location
                                .GetProperty("physicalLocation")
                                .GetProperty("region")
                                .GetProperty("startLine")
                                .GetInt32()
                        ));
                var rule = run.GetProperty("tool").GetProperty("driver").GetProperty("rules")[
                    diagnostic.GetProperty("ruleIndex").GetInt32()];
                Assert.Equal(
                    "https://chillicream.com/docs/foam/diagnostics/foam203",
                    rule.GetProperty("helpUri").GetString());
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    private static int StartLine(JsonElement diagnostic, string collection)
        => Assert.Single(diagnostic.GetProperty(collection).EnumerateArray())
            .GetProperty("physicalLocation").GetProperty("region").GetProperty("startLine").GetInt32();
}
