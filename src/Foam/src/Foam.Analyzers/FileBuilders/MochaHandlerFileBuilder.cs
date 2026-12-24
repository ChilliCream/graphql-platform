using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.FileBuilders;

/// <summary>
/// Prints a closed handler that enters the step once in Mocha's service scope.
/// </summary>
internal sealed class MochaHandlerFileBuilder(CodeWriter code, MochaHandlerInfo model, string record, string value)
{
    private const string Mocha = "global::Mocha.Mediator.";
    private const string Services = "global::Microsoft.Extensions.DependencyInjection.";

    public void Write()
    {
        code.Open(
            $"public sealed class Handler(global::System.IServiceProvider services) : "
                + $"{Mocha}{model.Interface}<{model.Arguments}>");
        WriteExecutor();
        WriteHandleAsync();
        WriteRegister();
        WriteConfigure();
        code.Close();
    }

    // A handler instance keeps one provider for its whole lifetime, so one executor serves all its messages.
    private void WriteExecutor()
        => code.Line(
            "private readonly global::Foam.StepExecutor _executor = new("
                + $"{Services}ServiceProviderServiceExtensions.GetRequiredService<global::Foam.StepRuntime>(services), "
                + "services);");

    private void WriteHandleAsync()
    {
        code.Open(
            $"public async {model.Task} HandleAsync({record} {model.Parameter}, "
                + "global::System.Threading.CancellationToken cancellationToken)");
        code.Line(
            $"var outcome = await _executor.ExecuteAsync<{value}>({model.Parameter}, cancellationToken)"
                + ".ConfigureAwait(false);");
        code.Line(model.Return);
        code.Close();
    }

    private void WriteRegister()
    {
        code.Open($"internal static void Register({Mocha}IMediatorHostBuilder builder)");
        code.Line($"{Services}Extensions.ServiceCollectionDescriptorExtensions.TryAdd(");
        code.IncreaseIndent();
        code.Line($"builder.Services, new {Services}ServiceDescriptor(");
        code.IncreaseIndent();
        code.Line("typeof(Handler), static services => new Handler(services), builder.Options.ServiceLifetime));");
        code.DecreaseIndent();
        code.DecreaseIndent();
        code.Line($"{Mocha}MediatorHostBuilderExtensions.ConfigureMediator(builder,");
        code.IncreaseIndent();
        code.Line("static mediator => mediator.AddHandler<Handler>(Configure));");
        code.DecreaseIndent();
        code.Close();
    }

    private void WriteConfigure()
    {
        code.Open($"private static void Configure({Mocha}IMediatorHandlerDescriptor descriptor)");
        code.Line("var config = descriptor.Extend().Configuration;");
        code.Line($"config.MessageType = typeof({record});");
        if (model.RuntimeResponse is { } response)
        {
            code.Line($"config.ResponseType = typeof({response});");
        }
        code.Line($"config.Kind = {Mocha}MediatorHandlerKind.{model.Pipeline};");
        code.Line(
            $"config.Delegate = {Mocha}PipelineBuilder.Build{model.Pipeline}Pipeline<Handler, {model.Arguments}>();");
        code.Close();
    }
}
