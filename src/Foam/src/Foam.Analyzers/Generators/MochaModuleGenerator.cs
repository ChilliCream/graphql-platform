using System.Collections.Immutable;
using System.Text;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Only the module name and the set of message types affect registration.
/// </summary>
internal sealed class MochaModuleGenerator : ISyntaxGenerator<(ImmutableArray<string> Messages, string ModuleName)>
{
    private static readonly ISyntaxGenerator<(ImmutableArray<string>, string)> s_generator = new MochaModuleGenerator();

    public static void Register(
        IncrementalGeneratorInitializationContext context,
        IncrementalValueProvider<ImmutableArray<RecordOutput>> records)
    {
        var name = context.CompilationProvider.Select(static (compilation, _) => GetModuleName(compilation));
        var module = records
            .SelectMany(
                static (batch, _) =>
                    batch
                        .Select(static item => item.Record)
                        .Where(static step =>
                            step.Shape.Message is { IsVisibleToAssembly: true }
                            && step.Contract.CanProjectMessageResponse
                        )
                        .Select(static step =>
                            CSharpIdentifier.GetQualifiedName(step.Contract.Namespace, step.Contract.Name)
                        )
                        .ToImmutableArray())
            .Collect()
            .Combine(name)
            .WithTrackingName("Foam.Mocha.Module");

        context.RegisterSourceOutput(module, s_generator.Generate);
    }

    public void Generate(SourceProductionContext context, (ImmutableArray<string> Messages, string ModuleName) model)
    {
        var (messages, moduleName) = model;
        if (!messages.IsEmpty)
        {
            using IFileBuilder builder = new MochaModuleFileBuilder(moduleName, messages.Sort(StringComparer.Ordinal));
            context.AddSource(
                "Foam.Mocha.Module.g.cs",
                SourceText.From(builder.Build(context.CancellationToken), Encoding.UTF8));
        }
    }

    private static string GetModuleName(Compilation compilation)
    {
        var assembly = compilation.AssemblyName ?? "Foam";
        var name = assembly.Substring(assembly.LastIndexOf('.') + 1);
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        foreach (var attribute in symbols.MediatorModuleAttributes)
        {
            if (attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is string { Length: > 0 } module)
            {
                name = module;
                break;
            }
        }

        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (!char.IsLetterOrDigit(chars[i]))
            {
                chars[i] = '_';
            }
        }
        return new string(chars) + "Steps";
    }
}
