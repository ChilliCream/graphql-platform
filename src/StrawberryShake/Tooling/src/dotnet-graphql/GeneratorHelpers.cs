using HotChocolate.Language;
using StrawberryShake.CodeGeneration;
using StrawberryShake.CodeGeneration.CSharp;
using StrawberryShake.Tools.Configuration;
using static System.IO.Path;
using static GlobExpressions.Glob;

namespace StrawberryShake.Tools;

internal static class GeneratorHelpers
{
    private static readonly IDocumentHashProvider[] s_hashProviders =
    [
        GetHashProvider("md5"),
        GetHashProvider("sha1"),
        GetHashProvider("sha256")
    ];

    public static string[] GetConfigFiles(string path, IReadOnlyList<string> buildArtifacts)
    {
        const string pattern = "**/.graphqlrc.json";
        var files = Files(path, pattern).Select(t => Combine(path, t)).ToHashSet();
        files.ExceptWith(buildArtifacts);
        return files.ToArray();
    }

    public static string[] GetGraphQLDocuments(
        string path,
        string[] patterns,
        IReadOnlyList<string> buildArtifacts,
        string schemaPath)
    {
        IEnumerable<string> files =
        [
            ..
            patterns
                .SelectMany(pattern => Files(path, pattern))
                .Select(t => Combine(path, t)),
            Combine(path, schemaPath)
        ];

        var pathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        return files
            .Select(GetFullPath)
            .Distinct()
            .ExceptBy(buildArtifacts, GetFullPath, pathComparer)
            .Where(file => !IsPersistedOperation(file))
            .ToArray();
    }

    public static string[] GetPersistedOperationFiles(string outputDir)
        => Directory.Exists(outputDir)
            ? Directory.GetFiles(GetFullPath(outputDir), "*.graphql")
            : [];

    public static IReadOnlyList<string> GetBuildArtifacts(string path)
    {
        var artifacts = new List<string>();
        var objDir = Combine(path, "obj");
        var binDir = Combine(path, "bin");

        if (Directory.Exists(objDir))
        {
            artifacts.AddRange(
                Directory.GetFiles(
                    objDir, "*.*",
                    SearchOption.AllDirectories));
        }

        if (Directory.Exists(binDir))
        {
            artifacts.AddRange(
                Directory.GetFiles(
                    binDir, "*.*",
                    SearchOption.AllDirectories));
        }

        return artifacts;
    }

    public static CSharpGeneratorSettings CreateSettings(
        GraphQLConfig config,
        GenerateCommand.GenerateCommandArguments args,
        string rootNamespace)
    {
        var configSettings = config.Extensions.StrawberryShake;
        return new CSharpGeneratorSettings
        {
            ClientName = configSettings.Name,
            Namespace = configSettings.Namespace ?? args.RootNamespace ?? rootNamespace,
            AccessModifier = GetAccessModifier(configSettings.AccessModifier),
            StrictSchemaValidation =
                configSettings.StrictSchemaValidation ?? args.StrictSchemaValidation,
            EnableCovariantFieldMerging = configSettings.EnableCovariantFieldMerging ?? false,
            NoStore = configSettings.NoStore ?? args.NoStore,
            InputRecords = configSettings.Records.Inputs,
            EntityRecords = configSettings.Records.Entities,
            RazorComponents = configSettings.RazorComponents ?? args.RazorComponents,
            SingleCodeFile = configSettings.UseSingleFile ?? args.UseSingleFile,
            RequestStrategy = configSettings.RequestStrategy ?? args.Strategy,
            HashProvider = GetHashProvider(configSettings.HashAlgorithm ?? args.HashAlgorithm),
            TransportProfiles = MapTransportProfiles(configSettings.TransportProfiles)
        };
    }

    private static AccessModifier GetAccessModifier(string? accessModifier)
    {
        if (string.IsNullOrWhiteSpace(accessModifier))
        {
            return AccessModifier.Public;
        }

        return accessModifier switch
        {
            "public" => AccessModifier.Public,
            "internal" => AccessModifier.Internal,
            _ => throw new NotSupportedException($"The access modifier '{accessModifier}' is not supported.")
        };
    }

    // The name of a persisted operation file is the hash of its content.
    private static bool IsPersistedOperation(string file)
    {
        var fileName = GetFileNameWithoutExtension(file);

        if (!fileName.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        var content = File.ReadAllBytes(file);

        return s_hashProviders.Any(p => p.ComputeHash(content).Value == fileName);
    }

    private static IDocumentHashProvider GetHashProvider(string hashAlgorithm)
        => hashAlgorithm.ToLowerInvariant() switch
        {
            "md5" => new MD5DocumentHashProvider(HashFormat.Hex),
            "sha1" => new Sha1DocumentHashProvider(HashFormat.Hex),
            "sha256" => new Sha256DocumentHashProvider(HashFormat.Hex),
            _ => throw new NotSupportedException(
                $"The hash algorithm '{hashAlgorithm}' is not supported.")
        };

    private static List<TransportProfile> MapTransportProfiles(
        List<StrawberryShakeSettingsTransportProfile> transportProfileSettings)
    {
        var profiles = new List<TransportProfile>();

        foreach (var settings in transportProfileSettings)
        {
            profiles.Add(
                new TransportProfile(
                    settings.Name,
                    (TransportType)(int)settings.Default,
                    settings.Query.HasValue
                        ? (TransportType)(int)settings.Query
                        : null,
                    settings.Mutation.HasValue
                        ? (TransportType)(int)settings.Mutation
                        : null,
                    settings.Subscription.HasValue
                        ? (TransportType)(int)settings.Subscription
                        : null
                ));
        }

        return profiles;
    }
}
