using System.Text;
using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Binding;

/// <summary>
/// The signatures of the factories that this run is going to generate, and the interface of the steps they return.
/// </summary>
internal sealed class FactoryDeclarations(SyntaxTree tree)
{
    public SyntaxTree Tree { get; } = tree;

    private static void WriteFactories(
        StringBuilder text,
        string container,
        IEnumerable<StepFileInfo> steps,
        Func<StepFileInfo, IEnumerable<string>> readParameters,
        string? extension)
    {
        text.Append(container).AppendLine(" {");
        if (extension is not null)
        {
            text.Append(extension).AppendLine(" {");
        }
        foreach (var step in steps)
        {
            if (!step.OmitFactory)
            {
                text.Append("[global::Foam.StepFactoryAttribute] ")
                    .Append(step.FactorySignature(readParameters(step), isStaticExtension: extension is not null))
                    .AppendLine(" => throw null!;");
            }
        }
        if (extension is not null)
        {
            text.AppendLine("}");
        }
        text.AppendLine("}");
    }

    public static FactoryDeclarations Create(
        IEnumerable<DeclarationInfo> declarations,
        CSharpParseOptions options,
        CancellationToken cancellationToken)
    {
        var records = declarations.Select(static item => new RecordGenerationInfo(item.Shape, item.Contract));
        var file = SourceFileInfo.Create(new EquatableArray<RecordGenerationInfo>(records), cancellationToken);
        var text = new StringBuilder("#nullable enable\n");
        foreach (var alias in file.Aliases)
        {
            text.Append("extern alias ").Append(alias).AppendLine(";");
        }
        foreach (var group in file.Namespaces)
        {
            if (group.Name.Length != 0)
            {
                text.Append("namespace ").Append(group.Name).AppendLine(" {");
            }
            if (group.Group is null || group.Steps.Any(static step => !step.OmitFactory))
            {
                WriteFactories(
                    text,
                    group.FactoryDeclaration,
                    group.Steps,
                    static step => step.FactoryParameters,
                    group.ExtensionBlock);
            }
            if (!group.Extensions.IsEmpty)
            {
                WriteFactories(
                    text,
                    group.ChainDeclaration,
                    group.Extensions,
                    static step => step.ExtensionParameters,
                    extension: null);
            }
            foreach (var step in group.Steps)
            {
                foreach (var type in group.Group?.Types ?? default)
                {
                    text.Append(type.Declaration).AppendLine(" {");
                }
                text.Append(step.PartialDeclaration).Append(" : global::Foam.IStep<").Append(step.Value).Append('>');
                if (step.ResultConversion is { } conversion)
                {
                    text.Append(" { ").Append(conversion).AppendLine(" }");
                }
                else
                {
                    text.AppendLine(";");
                }
                foreach (var _ in group.Group?.Types ?? default)
                {
                    text.AppendLine("}");
                }
            }
            if (group.Name.Length != 0)
            {
                text.AppendLine("}");
            }
        }
        return new(
            CSharpSyntaxTree.ParseText(
                SourceText.From(text.ToString(), Encoding.UTF8),
                options,
                "Foam.FactoryDeclarations.g.cs",
                cancellationToken));
    }
}
