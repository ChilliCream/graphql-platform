using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.FileBuilders;

/// <summary>
/// Prints the partial methods that give the fields of step resolvers their type and run the step.
/// </summary>
internal sealed class HotChocolateFileBuilder(EquatableArray<HotChocolateResolverInfo> fields) : FileBuilderBase
{
    private const string Field =
        "global::HotChocolate.Types.IDescriptorExtension<"
        + "global::HotChocolate.Types.Descriptors.Configurations.ObjectFieldConfiguration>";

    protected override void WriteFile(CancellationToken cancellationToken)
    {
        WriteHeader("#nullable enable", "CS1591");
        WriteExternAliases();

        foreach (var type in fields.GroupBy(static field => (field.Namespace, field.Class)))
        {
            Writer.Line();
            if (type.Key.Namespace.Length > 0)
            {
                BeginNamespace(type.Key.Namespace);
            }
            BeginType("partial class " + CSharpIdentifier.Escape(type.Key.Class));
            foreach (var field in type)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteConfigureMethod(field);
            }
            EndType();
            if (type.Key.Namespace.Length > 0)
            {
                EndNamespace();
            }
        }

        WriteStepField();
    }

    private void WriteExternAliases()
    {
        var aliases = fields
            .SelectMany(static field => new[] { field.StepType, field.Value! })
            .Select(static type => SyntaxFactory.ParseTypeName(type))
            .SelectMany(static type => type.DescendantNodesAndSelf().OfType<AliasQualifiedNameSyntax>())
            .Select(static name => name.Alias.Identifier)
            .Where(static alias => !alias.IsKind(SyntaxKind.GlobalKeyword))
            .Select(static alias => alias.Text);
        foreach (var alias in new SortedSet<string>(aliases, StringComparer.Ordinal))
        {
            Writer.Line($"extern alias {alias};");
        }
    }

    private void WriteConfigureMethod(HotChocolateResolverInfo field)
    {
        Writer.Line($"static partial void {field.ConfigureMethod}({Field} field)");
        Writer.IncreaseIndent();
        Writer.Line($"=> global::Foam.Generated.StepField.Configure<{field.StepType}, {field.Value}>(");
        Writer.IncreaseIndent();
        if (!field.HasPostProcessor && FindItemOfQuery(field.Value!) is { } item)
        {
            Writer.Line($"field, static {field.Value} () => throw null!,");
            Writer.Line($"global::HotChocolate.Execution.ListPostProcessor<{item}>.Default);");
        }
        else
        {
            Writer.Line($"field, static {field.Value} () => throw null!);");
        }
        Writer.DecreaseIndent();
        Writer.DecreaseIndent();
    }

    // Gets the item type of the values that Hot Chocolate's list post-processor reads into a list.
    private static string? FindItemOfQuery(string value)
    {
        var type = SyntaxFactory.ParseTypeName(value);
        if (type is NullableTypeSyntax nullable)
        {
            type = nullable.ElementType;
        }
        return type is QualifiedNameSyntax { Right: GenericNameSyntax name } qualified
            && $"{qualified.Left}.{name.Identifier.Text}"
                is "global::System.Collections.Generic.IAsyncEnumerable"
                    or "global::System.Linq.IQueryable"
                    or "global::HotChocolate.IExecutable"
                ? name.TypeArgumentList.Arguments[0].ToString()
                : null;
    }

    private void WriteStepField()
    {
        Writer.Line();
        BeginNamespace("Foam.Generated");
        BeginType("file static class StepField");

        Writer.Line("// The value is never requested. Hot Chocolate reads its nullability from the attributes that the");
        Writer.Line("// compiler writes on the method, as it does for a resolver that returns the value.");
        Writer.Line("internal static void Configure<TStep, T>(");
        Writer.IncreaseIndent();
        Writer.Line($"{Field} field,");
        Writer.Line("global::System.Func<T> value,");
        Writer.Line("global::HotChocolate.Execution.IResolverResultPostProcessor? postProcessor = null)");
        Writer.DecreaseIndent();
        Writer.OpenBlock();
        Writer.Line("var configuration = field.Configuration;");
        Writer.Line("// Overloads share one field, which can belong to a method that returns no step.");
        Writer.Line("if (configuration.ResultType != typeof(TStep)");
        Writer.IncreaseIndent();
        Writer.Line("&& configuration.ResultType != typeof(global::System.Threading.Tasks.Task<TStep>)");
        Writer.Line("&& configuration.ResultType != typeof(global::System.Threading.Tasks.ValueTask<TStep>))");
        Writer.DecreaseIndent();
        Writer.OpenBlock();
        Writer.Line("return;");
        Writer.Close();
        Writer.Line();
        Writer.Line("var type = configuration.Type switch");
        Writer.OpenBlock();
        Writer.Line("global::HotChocolate.Types.Descriptors.FactoryTypeReference factory => factory.TypeDefinition,");
        Writer.Line("var reference => reference as global::HotChocolate.Types.Descriptors.ExtendedTypeReference");
        Writer.Close(";");
        Writer.Line("// An attribute of the resolver can have given the field another type.");
        Writer.Open("if (type?.Type.Type == typeof(TStep))");
        Writer.Line("configuration.Type = field.Context.TypeInspector.GetReturnTypeRef(");
        Writer.IncreaseIndent();
        Writer.Line("value.Method,");
        Writer.Line("global::HotChocolate.Types.TypeContext.Output);");
        Writer.DecreaseIndent();
        Writer.Close();
        Writer.Line();
        Writer.Line("configuration.ResultType = typeof(T);");
        Writer.Line("configuration.ResultPostProcessor ??= postProcessor;");
        Writer.Line("// The resolver is compiled by then. It has to return the value instead of the step,");
        Writer.Line("// because result formatters run before every middleware.");
        Writer.Line("field.OnBeforeCompletion(static (_, configuration) =>");
        Writer.OpenBlock();
        Writer.Open("if (configuration.Resolver is { } resolver)");
        Writer.Line("configuration.Resolvers = new(context => ExecuteAsync<T>(resolver, context));");
        Writer.Close();
        Writer.Close(");");
        Writer.Close();
        Writer.Line();

        Writer.Line("private static async global::System.Threading.Tasks.ValueTask<object?> ExecuteAsync<T>(");
        Writer.IncreaseIndent();
        Writer.Line("global::HotChocolate.Resolvers.FieldResolverDelegate resolver,");
        Writer.Line("global::HotChocolate.Resolvers.IResolverContext context)");
        Writer.DecreaseIndent();
        Writer.OpenBlock();
        Writer.Line("var resolved = await resolver(context).ConfigureAwait(false);");
        Writer.Open("if (resolved is not global::Foam.IStep<T> step)");
        Writer.Line("return resolved;");
        Writer.Close();
        Writer.Line();
        Writer.Line("var executor = global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions");
        Writer.IncreaseIndent();
        Writer.Line(".GetRequiredService<global::Foam.IStepExecutor>(context.Services);");
        Writer.DecreaseIndent();
        Writer.Line("var result = await executor.ExecuteAsync<T>(step, context.RequestAborted).ConfigureAwait(false);");
        Writer.Open("if (result.IsOk)");
        Writer.Line("return result.Value;");
        Writer.Close();
        Writer.Line();
        Writer.Line("// A result formatter would format a returned error like a value.");
        Writer.Line("context.ReportError(");
        Writer.IncreaseIndent();
        Writer.Line("global::HotChocolate.ErrorBuilder.New()");
        Writer.IncreaseIndent();
        Writer.Line(".SetMessage(\"The step failed.\")");
        Writer.Line(".SetPath(context.Path)");
        Writer.Line(".Build());");
        Writer.DecreaseIndent();
        Writer.DecreaseIndent();
        Writer.Line("return null;");
        Writer.Close();

        EndType();
        EndNamespace();
    }
}
