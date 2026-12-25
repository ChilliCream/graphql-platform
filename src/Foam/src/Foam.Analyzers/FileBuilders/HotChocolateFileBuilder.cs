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
        var values = fields.Select(static field => SyntaxFactory.ParseTypeName(field.Value!)).ToArray();
        WriteExternAliases([.. values, .. fields.Select(static field => SyntaxFactory.ParseTypeName(field.StepType))]);

        foreach (var type in fields
            .Select((field, index) => (Info: field, Value: values[index]))
            .GroupBy(static field => (field.Info.Namespace, field.Info.Class)))
        {
            Writer.Line();
            if (type.Key.Namespace.Length > 0)
            {
                BeginNamespace(type.Key.Namespace);
            }
            BeginType("partial class " + CSharpIdentifier.Escape(type.Key.Class));
            foreach (var (field, value) in type)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteConfigureMethod(field, value);
            }
            EndType();
            if (type.Key.Namespace.Length > 0)
            {
                EndNamespace();
            }
        }

        WriteStepField();
    }

    private void WriteExternAliases(TypeSyntax[] types)
    {
        var aliases = types
            .SelectMany(static type => type.DescendantNodesAndSelf().OfType<AliasQualifiedNameSyntax>())
            .Select(static name => name.Alias.Identifier)
            .Where(static alias => !alias.IsKind(SyntaxKind.GlobalKeyword))
            .Select(static alias => alias.Text);
        foreach (var alias in new SortedSet<string>(aliases, StringComparer.Ordinal))
        {
            Writer.Line($"extern alias {alias};");
        }
    }

    private void WriteConfigureMethod(HotChocolateResolverInfo field, TypeSyntax value)
    {
        Writer.Line($"static partial void {field.ConfigureMethod}({Field} field)");
        Writer.IncreaseIndent();
        var nullable = new List<string>();
        ReadNullability(value, nullable);
        Writer.Line($"=> global::Foam.Generated.StepField.Configure<{field.StepType}, {field.Value}>(");
        Writer.IncreaseIndent();
        Writer.Line($"field, {string.Join(", ", nullable)});");
        Writer.DecreaseIndent();
        Writer.DecreaseIndent();
    }

    // Hot Chocolate takes one flag for the type and one for each of its parts, from the outside to the inside.
    private static void ReadNullability(TypeSyntax type, List<string> flags)
    {
        flags.Add(type is NullableTypeSyntax ? "true" : "false");
        if (type is NullableTypeSyntax nullable)
        {
            type = nullable.ElementType;
        }
        switch (type)
        {
            case ArrayTypeSyntax array:
                // 'T[][]' is one array syntax with two ranks.
                for (var i = 1; i < array.RankSpecifiers.Count; i++)
                {
                    flags.Add("false");
                }
                ReadNullability(array.ElementType, flags);
                break;
            case TupleTypeSyntax tuple:
                foreach (var element in tuple.Elements)
                {
                    ReadNullability(element.Type, flags);
                }
                break;
            default:
                ReadTypeArguments(type, flags);
                break;
        }
    }

    private static void ReadTypeArguments(TypeSyntax type, List<string> flags)
    {
        switch (type)
        {
            case QualifiedNameSyntax name:
                ReadTypeArguments(name.Left, flags);
                ReadTypeArguments(name.Right, flags);
                break;
            case AliasQualifiedNameSyntax name:
                ReadTypeArguments(name.Name, flags);
                break;
            case GenericNameSyntax name:
                foreach (var argument in name.TypeArgumentList.Arguments)
                {
                    ReadNullability(argument, flags);
                }
                break;
        }
    }

    private void WriteStepField()
    {
        Writer.Line();
        BeginNamespace("Foam.Generated");
        BeginType("file static class StepField");

        Writer.Open($"internal static void Configure<TStep, T>({Field} field, params bool?[] nullable)");
        Writer.Line("var configuration = field.Configuration;");
        Writer.Line("var type = configuration.Type switch");
        Writer.OpenBlock();
        Writer.Line("global::HotChocolate.Types.Descriptors.FactoryTypeReference factory => factory.TypeDefinition,");
        Writer.Line("var reference => reference as global::HotChocolate.Types.Descriptors.ExtendedTypeReference");
        Writer.Close(";");
        Writer.Line("// An attribute of the resolver can have given the field another type.");
        Writer.Open("if (type?.Type.Type == typeof(TStep))");
        Writer.Line("configuration.Type = global::HotChocolate.Types.Descriptors.TypeReference.Create(");
        Writer.IncreaseIndent();
        Writer.Line("field.Context.TypeInspector.GetType(typeof(T), nullable),");
        Writer.Line("global::HotChocolate.Types.TypeContext.Output);");
        Writer.DecreaseIndent();
        Writer.Close();
        Writer.Line();
        Writer.Line("configuration.ResultType = typeof(T);");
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
