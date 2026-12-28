using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace StrawberryShake.Tools.MSBuild;

public sealed partial class StrawberryShakeTargetsTests : IDisposable
{
    private const string OutdatedCode = "// outdated";

    private readonly string _directory =
        Directory.CreateTempSubdirectory("strawberryshake-targets-").FullName;

    public StrawberryShakeTargetsTests()
    {
        CreatePackage("1.0.0");
        WriteProjectFile("Directory.Build.props", CreateBuildProperties("1.0.0", "Demo"));
        WriteProjectFile(
            "Demo.csproj",
            """
            <Project>
              <Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk" />
              <Import Project="$(PackageDirectory)/build/StrawberryShake.Server.props" />
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk" />
              <Import Project="$(PackageDirectory)/build/StrawberryShake.Server.targets" />
            </Project>
            """);
        WriteProjectFile(".graphqlrc.json", CreateConfiguration("DemoClient"));
        WriteProjectFile(
            "schema.graphql",
            """
            type Query {
                foo: String
                bar: String
            }
            """);
        WriteProjectFile("GetFoo.graphql", "query GetFoo { foo }");
        WriteProjectFile("GetBar.graphql", "query GetBar { bar }");
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_KeepCode_When_NothingChanged()
    {
        // arrange
        await RunTargetAsync("GenerateGraphQLCode");
        ReplaceGeneratedCode("DemoClient");

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.Equal(OutdatedCode, ReadGeneratedCode("DemoClient"));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_KeepCode_When_DocumentCopiedToOutput()
    {
        // arrange
        await RunTargetAsync("GenerateGraphQLCode");
        ReplaceGeneratedCode("DemoClient");
        WriteProjectFile("bin/schema.graphql", "type Query { foo: String }");

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.Equal(OutdatedCode, ReadGeneratedCode("DemoClient"));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_KeepCode_When_PersistedOperationsWritten()
    {
        // arrange
        WriteProjectFile("Directory.Build.targets", CreatePersistedOperationsProperties());
        await RunTargetAsync("GenerateGraphQLCode");
        ReplaceGeneratedCode("DemoClient");

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.Equal(OutdatedCode, ReadGeneratedCode("DemoClient"));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_ReplacePersistedOperations_When_DocumentChanged()
    {
        // arrange
        WriteProjectFile("Directory.Build.targets", CreatePersistedOperationsProperties());
        await RunTargetAsync("GenerateGraphQLCode");
        var persistedOperations = GetPersistedOperationFileNames();
        WriteProjectFile("GetFoo.graphql", "query GetFoo { renamed: foo }");

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.Equal(2, persistedOperations.Length);
        Assert.Equal(2, GetPersistedOperationFileNames().Length);
        Assert.Single(GetPersistedOperationFileNames().Intersect(persistedOperations));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_GenerateCode_When_PackageVersionChanged()
    {
        // arrange
        await RunTargetAsync("GenerateGraphQLCode");
        ReplaceGeneratedCode("DemoClient");
        CreatePackage("2.0.0");
        WriteProjectFile("Directory.Build.props", CreateBuildProperties("2.0.0", "Demo"));

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.NotEqual(OutdatedCode, ReadGeneratedCode("DemoClient"));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_GenerateCode_When_BuildPropertyChanged()
    {
        // arrange
        await RunTargetAsync("GenerateGraphQLCode");
        ReplaceGeneratedCode("DemoClient");
        WriteProjectFile("Directory.Build.props", CreateBuildProperties("1.0.0", "Other"));

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.NotEqual(OutdatedCode, ReadGeneratedCode("DemoClient"));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_GenerateCode_When_DocumentInExcludedFolderChanged()
    {
        // arrange
        WriteProjectFile(
            "Directory.Build.targets",
            """
            <Project>
              <PropertyGroup>
                <DefaultItemExcludes>$(DefaultItemExcludes);operations/**</DefaultItemExcludes>
              </PropertyGroup>
            </Project>
            """);
        WriteProjectFile("operations/GetBaz.graphql", "query GetBaz { foo }");
        await RunTargetAsync("GenerateGraphQLCode");
        ReplaceGeneratedCode("DemoClient");
        WriteProjectFile("operations/GetBaz.graphql", "query GetBaz { bar }");

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.NotEqual(OutdatedCode, ReadGeneratedCode("DemoClient"));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_GenerateCode_When_DocumentRemoved()
    {
        // arrange
        await RunTargetAsync("GenerateGraphQLCode");
        ReplaceGeneratedCode("DemoClient");
        File.Delete(Path.Combine(ProjectDirectory, "GetBar.graphql"));

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.NotEqual(OutdatedCode, ReadGeneratedCode("DemoClient"));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_ReplaceClient_When_ClientRenamed()
    {
        // arrange
        await RunTargetAsync("GenerateGraphQLCode");
        WriteProjectFile(".graphqlrc.json", CreateConfiguration("RenamedClient"));

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.Equal("RenamedClient.Client.cs", Assert.Single(GetGeneratedFileNames()));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_PersistAllOperations_When_ClientsShareDirectory()
    {
        // arrange
        WriteProjectFile("Directory.Build.targets", CreatePersistedOperationsProperties());
        AddOtherClient();

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.Equal(["GetBar", "GetBaz", "GetFoo"], ReadPersistedOperationNames("*.graphql"));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_PersistAllOperations_When_RelayFormatUsed()
    {
        // arrange
        WriteProjectFile(
            "Directory.Build.targets",
            CreatePersistedOperationsProperties(
                "<GraphQLPersistedOperationFormat>relay</GraphQLPersistedOperationFormat>"));
        AddOtherClient();

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.Equal(["GetBar", "GetBaz", "GetFoo"], ReadPersistedOperationNames("*.json"));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_ReplacePersistedOperations_When_HashChanged()
    {
        // arrange
        WriteProjectFile("Directory.Build.targets", CreatePersistedOperationsProperties());
        await RunTargetAsync("GenerateGraphQLCode");
        var persistedOperations = GetPersistedOperationFileNames();
        WriteProjectFile(
            "Directory.Build.targets",
            CreatePersistedOperationsProperties("<GraphQLRequestHash>sha256</GraphQLRequestHash>"));

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.Equal(2, persistedOperations.Length);
        Assert.Equal(2, GetPersistedOperationFileNames().Length);
        Assert.Empty(GetPersistedOperationFileNames().Intersect(persistedOperations));
    }

    [Theory]
    [InlineData("md5", "<GraphQLPersistedOperationOutput>other</GraphQLPersistedOperationOutput>")]
    [InlineData("md5", "<GraphQLPersistedOperationFormat>relay</GraphQLPersistedOperationFormat>")]
    [InlineData("md5", "<GraphQLPersistedOperationOutput />")]
    [InlineData("sha1", "<GraphQLPersistedOperationOutput />")]
    [InlineData("sha256", "<GraphQLPersistedOperationOutput />")]
    public async Task GenerateGraphQLCode_Should_IgnorePersistedOperations_When_ExportChanged(
        string hashAlgorithm,
        string changedProperty)
    {
        // arrange
        var hashProperty = $"<GraphQLRequestHash>{hashAlgorithm}</GraphQLRequestHash>";
        WriteProjectFile(
            "Directory.Build.targets",
            CreatePersistedOperationsProperties(hashProperty));
        await RunTargetAsync("GenerateGraphQLCode");
        ReplaceGeneratedCode("DemoClient");
        WriteProjectFile(
            "Directory.Build.targets",
            CreatePersistedOperationsProperties(hashProperty + changedProperty));

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.Equal(2, GetPersistedOperationFileNames().Length);
        Assert.NotEqual(OutdatedCode, ReadGeneratedCode("DemoClient"));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_KeepPersistedOperations_When_OneClientFails()
    {
        // arrange
        WriteProjectFile("Directory.Build.targets", CreatePersistedOperationsProperties());
        AddOtherClient();
        await RunTargetAsync("GenerateGraphQLCode");
        WriteProjectFile("GetFoo.graphql", "query GetFoo { renamed: foo }");
        WriteProjectFile("other/GetBaz.graphql", "query GetBaz { unknown }");
        var persistedOperations = GetPersistedOperationFileNames();

        // act
        await RunTargetAsync("GenerateGraphQLCode", expectSuccess: false);

        // assert
        Assert.Equal(3, persistedOperations.Length);
        Assert.Equal(persistedOperations.Order(), GetPersistedOperationFileNames().Order());
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_RemoveClient_When_ConfigurationRemoved()
    {
        // arrange
        AddOtherClient();
        await RunTargetAsync("GenerateGraphQLCode");
        var generatedFileNames = GetGeneratedFileNames();
        File.Delete(Path.Combine(ProjectDirectory, "other", ".graphqlrc.json"));

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.Equal(2, generatedFileNames.Length);
        Assert.Equal("DemoClient.Client.cs", Assert.Single(GetGeneratedFileNames()));
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_RemoveClient_When_AllDocumentsRemoved()
    {
        // arrange
        await RunTargetAsync("GenerateGraphQLCode");
        var generatedFileNames = GetGeneratedFileNames();

        foreach (var file in Directory.GetFiles(ProjectDirectory, "*.graphql"))
        {
            File.Delete(file);
        }

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.Equal("DemoClient.Client.cs", Assert.Single(generatedFileNames));
        Assert.Empty(GetGeneratedFileNames());
    }

    [Fact]
    public async Task GenerateGraphQLCode_Should_RemoveClient_When_OnlyPersistedOperationsRemain()
    {
        // arrange
        WriteProjectFile("Directory.Build.targets", CreatePersistedOperationsProperties());
        await RunTargetAsync("GenerateGraphQLCode");

        foreach (var file in Directory.GetFiles(ProjectDirectory, "*.graphql"))
        {
            File.Delete(file);
        }

        // act
        await RunTargetAsync("GenerateGraphQLCode");

        // assert
        Assert.Equal(2, GetPersistedOperationFileNames().Length);
        Assert.Empty(GetGeneratedFileNames());
    }

    [Fact]
    public async Task Clean_Should_RemoveGeneratedCode_When_ClientWasGenerated()
    {
        // arrange
        await RunTargetAsync("GenerateGraphQLCode");

        // act
        await RunTargetAsync("Clean");

        // assert
        Assert.Empty(GetGeneratedFileNames());
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string GeneratedCodeDirectory
        => Path.Combine(ProjectDirectory, "obj", "Debug", "net10.0", "berry");

    private string PersistedOperationsDirectory
        => Path.Combine(ProjectDirectory, "persisted-operations");

    private string ProjectDirectory => Path.Combine(_directory, "project");

    private void AddOtherClient()
    {
        WriteProjectFile("other/.graphqlrc.json", CreateConfiguration("OtherClient"));
        WriteProjectFile("other/schema.graphql", "type Query { baz: String }");
        WriteProjectFile("other/GetBaz.graphql", "query GetBaz { baz }");
        WriteProjectFile(
            ".graphqlrc.json",
            CreateConfiguration("DemoClient", documents: "*.graphql"));
    }

    private void CreatePackage(string version)
    {
        var packageDirectory = GetPackageDirectory(version);
        var buildDirectory = Path.Combine(packageDirectory, "build");
        var sourceDirectory = GetMetadata("MetaPackagesDirectory");
        Directory.CreateDirectory(buildDirectory);

        CopyPackageFile(
            Path.Combine(sourceDirectory, "Server", "MSBuild", "StrawberryShake.Server.props"),
            Path.Combine(buildDirectory, "StrawberryShake.Server.props"));
        CopyPackageFile(
            Path.Combine(sourceDirectory, "Common", "MSBuild", "StrawberryShake.targets"),
            Path.Combine(buildDirectory, "StrawberryShake.Server.targets"));

        // The .NET SDK that runs the build selects one of these directories.
        CopyDirectory(
            GetMetadata("ToolDirectory"),
            Path.Combine(packageDirectory, "tools", "net10"));
        CopyDirectory(
            GetMetadata("ToolDirectory"),
            Path.Combine(packageDirectory, "tools", "net11"));
    }

    private string[] GetGeneratedFileNames() => GetFileNames(GeneratedCodeDirectory, "*.cs");

    private string[] GetPersistedOperationFileNames()
        => GetFileNames(PersistedOperationsDirectory, "*.graphql");

    private string GetPackageDirectory(string version)
        => Path.Combine(_directory, "packages", version);

    private string ReadGeneratedCode(string clientName)
        => File.ReadAllText(Path.Combine(GeneratedCodeDirectory, $"{clientName}.Client.cs"));

    private string[] ReadPersistedOperationNames(string searchPattern)
        => Directory.GetFiles(PersistedOperationsDirectory, searchPattern)
            .SelectMany(f => OperationNameRegex().Matches(File.ReadAllText(f)))
            .Select(m => m.Groups[1].Value)
            .Order()
            .ToArray();

    private void ReplaceGeneratedCode(string clientName)
        => File.WriteAllText(
            Path.Combine(GeneratedCodeDirectory, $"{clientName}.Client.cs"),
            OutdatedCode);

    private async Task RunTargetAsync(string target, bool expectSuccess = true)
    {
        var startInfo = new ProcessStartInfo(
            "dotnet",
            ["msbuild", "Demo.csproj", $"-target:{target}", "-nodeReuse:false"])
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            WorkingDirectory = ProjectDirectory
        };

        startInfo.Environment.Remove("MSBUILD_EXE_PATH");
        startInfo.Environment.Remove("MSBuildExtensionsPath");
        startInfo.Environment.Remove("MSBuildSDKsPath");

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.True((process.ExitCode == 0) == expectSuccess, await output + await error);
    }

    private void WriteProjectFile(string fileName, string content)
    {
        var file = Path.Combine(ProjectDirectory, fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private string CreateBuildProperties(string packageVersion, string rootNamespace)
        => $"""
            <Project>
              <PropertyGroup>
                <PackageDirectory>{GetPackageDirectory(packageVersion)}</PackageDirectory>
                <RootNamespace>{rootNamespace}</RootNamespace>
              </PropertyGroup>
            </Project>
            """;

    private static string CreateConfiguration(
        string clientName,
        string documents = "**/*.graphql")
        => $$"""
            {
              "schema": "schema.graphql",
              "documents": "{{documents}}",
              "extensions": {
                "strawberryShake": {
                  "name": "{{clientName}}",
                  "url": "http://localhost/graphql"
                }
              }
            }
            """;

    private static string CreatePersistedOperationsProperties(string additionalProperties = "")
        => $"""
            <Project>
              <PropertyGroup>
                <GraphQLPersistedOperationOutput>./persisted-operations</GraphQLPersistedOperationOutput>
                {additionalProperties}
              </PropertyGroup>
            </Project>
            """;

    private static void CopyDirectory(string sourceDirectory, string targetDirectory)
    {
        foreach (var file in Directory.GetFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(
                targetDirectory,
                Path.GetRelativePath(sourceDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    // NuGet keeps the time at which a file was packed, which is before the project was built.
    private static void CopyPackageFile(string sourceFile, string targetFile)
    {
        File.Copy(sourceFile, targetFile);
        File.SetLastWriteTimeUtc(targetFile, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    private static string[] GetFileNames(string directory, string searchPattern)
        => Directory.Exists(directory)
            ? [.. new DirectoryInfo(directory).GetFiles(searchPattern).Select(f => f.Name)]
            : [];

    [GeneratedRegex(@"query (\w+)")]
    private static partial Regex OperationNameRegex();

    private static string GetMetadata(string key)
        => typeof(StrawberryShakeTargetsTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == key)
            .Value!;
}
