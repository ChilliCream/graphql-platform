using ChilliCream.Nitro.CommandLine.Commands.Clients.List;

namespace ChilliCream.Nitro.CommandLine.Commands.Clients;

internal sealed class ClientCommand : Command
{
    public ClientCommand() : base("client")
    {
        Description = "Manage clients.";

        Subcommands.Add(new PublishClientCommand());
        Subcommands.Add(new UnpublishClientCommand());
        Subcommands.Add(new ValidateClientCommand());
        Subcommands.Add(new UploadClientCommand());
        Subcommands.Add(new CreateClientCommand());
        Subcommands.Add(new DeleteClientCommand());
        Subcommands.Add(new ListClientCommand());
        Subcommands.Add(new ShowClientCommand());
        Subcommands.Add(new DownloadClientCommand());
    }
}
