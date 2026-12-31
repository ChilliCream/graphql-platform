using ChilliCream.Nitro.CommandLine.Commands.Agent;
using ChilliCream.Nitro.CommandLine.Commands.ApiKeys;
using ChilliCream.Nitro.CommandLine.Commands.Apis;
using ChilliCream.Nitro.CommandLine.Commands.Clients;
using ChilliCream.Nitro.CommandLine.Commands.Environments;
using ChilliCream.Nitro.CommandLine.Commands.Fusion;
using ChilliCream.Nitro.CommandLine.Commands.Launch;
using ChilliCream.Nitro.CommandLine.Commands.Login;
using ChilliCream.Nitro.CommandLine.Commands.Logout;
using ChilliCream.Nitro.CommandLine.Commands.Mcp;
using ChilliCream.Nitro.CommandLine.Commands.OpenApi;
using ChilliCream.Nitro.CommandLine.Commands.PersonalAccessTokens;
using ChilliCream.Nitro.CommandLine.Commands.Schemas;
using ChilliCream.Nitro.CommandLine.Commands.Stages;
using ChilliCream.Nitro.CommandLine.Commands.Status;
using ChilliCream.Nitro.CommandLine.Commands.Telemetry;
using ChilliCream.Nitro.CommandLine.Commands.Workspaces;
using ChilliCream.Nitro.CommandLine.Helpers;

namespace ChilliCream.Nitro.CommandLine;

/// <summary>
/// The root command of the Nitro CLI.
/// </summary>
internal sealed class NitroRootCommand : RootCommand
{
    public NitroRootCommand()
    {
        Description = "Nitro CLI";

        Subcommands.Add(new AgentCommand());
        Subcommands.Add(new ApiKeyCommand());
        Subcommands.Add(new ApiCommand());
        Subcommands.Add(new ClientCommand());
        Subcommands.Add(new EnvironmentCommand());
        Subcommands.Add(new FusionCommand());
        Subcommands.Add(new LaunchCommand());
        Subcommands.Add(new LoginCommand());
        Subcommands.Add(new LogoutCommand());
        Subcommands.Add(new McpCommand());
        Subcommands.Add(new OpenApiCommand());
        Subcommands.Add(new PersonalAccessTokenCommand());
        Subcommands.Add(new SchemaCommand());
        Subcommands.Add(new StageCommand());
        Subcommands.Add(new StatusCommand());
        Subcommands.Add(new TelemetryCommand());
        Subcommands.Add(new WorkspaceCommand());

        CommandExamples.Install(this);
    }
}
