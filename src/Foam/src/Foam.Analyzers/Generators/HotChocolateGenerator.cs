using System.Collections.Immutable;
using System.Text;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Completes the GraphQL fields of the resolvers that return a step. Hot Chocolate's source generator declares and
/// calls a partial method for each of them.
/// </summary>
internal sealed class HotChocolateGenerator : ISyntaxGenerator<EquatableArray<HotChocolateResolverInfo>>
{
    private const string UnitValue = "global::" + WellKnownTypes.Unit;

    private static readonly ISyntaxGenerator<EquatableArray<HotChocolateResolverInfo>> s_generator =
        new HotChocolateGenerator();

    // The attributes that mark a class or a method, and the kind of the resolvers found there.
    private static readonly (string Attribute, HotChocolateResolverKind Kind)[] s_attributes =
    [
        (WellKnownTypes.GraphQLQueryTypeAttribute, HotChocolateResolverKind.QueryType),
        (WellKnownTypes.GraphQLMutationTypeAttribute, HotChocolateResolverKind.MutationType),
        (WellKnownTypes.GraphQLObjectTypeAttribute, HotChocolateResolverKind.ObjectType),
        (WellKnownTypes.GraphQLQueryAttribute, HotChocolateResolverKind.QueryMethod),
        (WellKnownTypes.GraphQLMutationAttribute, HotChocolateResolverKind.MutationMethod)
    ];

    public static void Register(
        IncrementalGeneratorInitializationContext context,
        IncrementalValueProvider<ImmutableArray<RecordOutput>> records,
        IncrementalValueProvider<bool> isUnsupportedVersion)
    {
        var fields = FindResolvers(context)
            .Combine(records)
            .Combine(isUnsupportedVersion)
            .SelectMany(static (input, _) =>
            {
                var ((resolvers, steps), isUnsupported) = input;
                // The resolvers can return steps of a referenced project, which 'steps' does not contain.
                return !isUnsupported && ReadFields(resolvers, steps) is { Count: > 0 } found
                    ? ImmutableArray.Create(found)
                    : [];
            })
            .WithTrackingName("Foam.HotChocolate.Fields");

        context.RegisterSourceOutput(fields, s_generator.Generate);
    }

    /// <summary>
    /// Finds the resolvers that return a step, grouped by the class or the method that has the attribute.
    /// </summary>
    public static IncrementalValueProvider<ImmutableArray<EquatableArray<HotChocolateResolverInfo>>> FindResolvers(
        IncrementalGeneratorInitializationContext context)
        => s_attributes
            .Select(item => FindResolvers(context, item.Attribute, item.Kind).Collect())
            .Aggregate(static (left, right) =>
                left.Combine(right).Select(static (pair, _) => pair.Left.AddRange(pair.Right))
            );

    public void Generate(SourceProductionContext context, EquatableArray<HotChocolateResolverInfo> model)
    {
        using IFileBuilder builder = new HotChocolateFileBuilder(model);
        context.AddSource(
            "Foam.HotChocolate.g.cs",
            SourceText.From(builder.Build(context.CancellationToken), Encoding.UTF8));
    }

    // Looks only at files that contain the name of the attribute, so other projects pay nothing per method.
    private static IncrementalValuesProvider<EquatableArray<HotChocolateResolverInfo>> FindResolvers(
        IncrementalGeneratorInitializationContext context,
        string attribute,
        HotChocolateResolverKind kind)
        => context
            .SyntaxProvider.ForAttributeWithMetadataName(
                attribute,
                static (node, _) => node is ClassDeclarationSyntax or MethodDeclarationSyntax,
                (syntax, token) =>
                    HotChocolateResolverInspector.Read(
                        syntax.SemanticModel.Compilation,
                        syntax.TargetSymbol,
                        kind,
                        token))
            .WithTrackingName("Foam.HotChocolate.Resolvers");

    private static EquatableArray<HotChocolateResolverInfo> ReadFields(
        ImmutableArray<EquatableArray<HotChocolateResolverInfo>> resolvers,
        ImmutableArray<RecordOutput> records)
    {
        if (resolvers.IsEmpty)
        {
            return default;
        }

        var contracts = new Dictionary<StepIdentityInfo, StepContract>();
        foreach (var item in records)
        {
            contracts[item.Record.Contract.Identity] = item.Record.Contract;
        }

        var fields = new List<HotChocolateResolverInfo>();
        // Overloads of an operation method share one partial method.
        var methods = new HashSet<(string, string, string)>();
        foreach (var resolver in resolvers.SelectMany(static found => found))
        {
            // A generic step is a wrapper, whose contract does not list the errors of its child.
            if (resolver.Step.Arity == 0
                && ReadContract(resolver) is { Value: not (null or UnitValue) } field
                && methods.Add((resolver.Namespace, resolver.Class, resolver.ConfigureMethod)))
            {
                // The project of the step, or the step itself, can allow such an error type. This file cannot.
                fields.Add(field with { Errors = new(field.Errors.Where(static error => !error.IsUseReported)) });
            }
        }
        return new(fields);

        HotChocolateResolverInfo ReadContract(HotChocolateResolverInfo resolver)
            => resolver.Value is null && contracts.TryGetValue(resolver.Step, out var contract)
                ? resolver with { Value = contract.Value, Errors = contract.ErrorTypes }
                : resolver;
    }
}
