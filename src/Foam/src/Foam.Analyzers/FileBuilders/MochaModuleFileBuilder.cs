using System.Collections.Immutable;

namespace Foam.Analyzers.FileBuilders;

internal sealed class MochaModuleFileBuilder(string module, ImmutableArray<string> messages) : FileBuilderBase
{
    protected override void WriteFile(CancellationToken cancellationToken)
    {
        WriteHeader("#nullable enable", "CS1591");
        WriteFileScopedNamespace("Microsoft.Extensions.DependencyInjection");
        BeginType($"public static class Foam{module}MediatorExtensions");
        WriteModuleAttribute(cancellationToken);
        WriteRegistration(cancellationToken);
        EndType();
    }

    private void WriteModuleAttribute(CancellationToken cancellationToken)
    {
        Writer.Line("[global::Mocha.Mediator.MediatorModuleInfoAttribute(");
        Writer.IncreaseIndent();
        Writer.Line("MessageTypes = new global::System.Type[]");
        Writer.OpenBlock();
        foreach (var name in messages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Writer.Line($"typeof({name}),");
        }
        Writer.Close(",");
        Writer.Line("HandlerTypes = new global::System.Type[]");
        Writer.OpenBlock();
        foreach (var name in messages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Writer.Line($"typeof({name}.Handler),");
        }
        Writer.Close(")]");
        Writer.DecreaseIndent();
    }

    private void WriteRegistration(CancellationToken cancellationToken)
    {
        Writer.Line($"public static global::Mocha.Mediator.IMediatorHostBuilder Add{module}(");
        Writer.IncreaseIndent();
        Writer.Line("this global::Mocha.Mediator.IMediatorHostBuilder builder)");
        Writer.DecreaseIndent();
        Writer.OpenBlock();
        Writer.Line("global::System.ArgumentNullException.ThrowIfNull(builder);");
        Writer.Line(
            "global::Microsoft.Extensions.DependencyInjection.FoamServiceCollectionExtensions.AddFoam(builder.Services);");
        foreach (var name in messages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Writer.Line($"{name}.Handler.Register(builder);");
        }
        Writer.Line("global::Mocha.Mediator.MediatorHostBuilderExtensions.AddFailureCheck<global::Foam.IStepResult>(");
        Writer.IncreaseIndent();
        Writer.Line("builder,");
        Writer.Line("static result => !result.IsOk);");
        Writer.DecreaseIndent();
        Writer.Line("return builder;");
        Writer.Close();
    }
}
