using ChilliCream.Nitro.Client;

namespace ChilliCream.Nitro.CommandLine.Commands.Apis.Components;

internal sealed class ApiDetailPrompt
{
    private readonly IApiDetailPrompt_Api _data;

    private ApiDetailPrompt(IApiDetailPrompt_Api data)
    {
        _data = data;
    }

    public ApiDetailPromptResult ToObject()
    {
        return new ApiDetailPromptResult
        {
            Id = _data.Id,
            Name = _data.Name,
            Path = string.Join("/", _data.Path),
            Workspace = _data.Workspace is { } workspace
                ? new ApiDetailPromptWorkspace { Name = workspace.Name }
                : null,
            ApiDetailPromptSettings = new ApiDetailPromptSettings
            {
                ApiDetailPromptSchemaRegistry = new ApiDetailPromptSchemaRegistrySettings
                {
                    TreatDangerousAsBreaking = _data.Settings.SchemaRegistry.TreatDangerousAsBreaking,
                    AllowBreakingSchemaChanges = _data.Settings.SchemaRegistry.AllowBreakingSchemaChanges
                }
            }
        };
    }

    public static ApiDetailPrompt From(IApiDetailPrompt_Api data)
        => new(data);

    public sealed class ApiDetailPromptResult
    {
        public required string Id { get; init; }

        public required string Name { get; init; }

        public required string Path { get; init; }

        public required ApiDetailPromptWorkspace? Workspace { get; init; }

        public required ApiDetailPromptSettings ApiDetailPromptSettings { get; init; }
    }

    public sealed class ApiDetailPromptWorkspace
    {
        public required string Name { get; init; }
    }

    public sealed class ApiDetailPromptSettings
    {
        public required ApiDetailPromptSchemaRegistrySettings ApiDetailPromptSchemaRegistry { get; init; }
    }

    public sealed class ApiDetailPromptSchemaRegistrySettings
    {
        public required bool TreatDangerousAsBreaking { get; init; }

        public required bool AllowBreakingSchemaChanges { get; init; }
    }
}
