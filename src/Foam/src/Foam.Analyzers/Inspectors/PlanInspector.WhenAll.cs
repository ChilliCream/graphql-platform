using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class PlanInspector
{
    private PlanOperationInfo ReadWhenAll(
        InvocationExpressionSyntax call,
        LocationInfo site,
        SeparatedSyntaxList<ArgumentSyntax> args)
        => new WhenAllOperationInfo(
            site,
            ReadBranches(args),
            ReadTupleType(Model.GetSymbolInfo(call, CancellationToken).Symbol as IMethodSymbol, call));

    private EquatableArray<PlanOperationInfo> ReadBranches(SeparatedSyntaxList<ArgumentSyntax> args)
    {
        var branches = new PlanOperationInfo[args.Count];
        for (var i = 0; i < branches.Length; i++)
        {
            branches[i] = Read(SymbolExtensions.ArgumentFor(args, i, TupleItems.BranchNames[i]));
        }

        return new(branches);
    }

    // While a branch's factory receiver is still ungenerated, the compiler can put that factory's own type
    // parameter into the tuple. Leave such a type out and let the branches supply it.
    private string? ReadTupleType(IMethodSymbol? method, InvocationExpressionSyntax call)
        => method?.ReturnType is INamedTypeSymbol { TypeArguments.Length: 1 } result
        && PlanNodeSemanticInspector.CanNameHere(Model, result.TypeArguments[0], call.SpanStart)
        && !GuessedLoopTypes.Contains(Model, Symbols, call, result.TypeArguments[0], CancellationToken)
        && !UnboundValues.ReadsHelper(Model, call, CancellationToken, IsBareStep)
        && !context.IsGuess(call)
            ? FormatType(result.TypeArguments[0])
            : null;

    // A helper without a step of its name is rejected, and the type of C# keeps the message about it.
    private bool IsBareStep(SimpleNameSyntax name)
        => !(name.Parent is MemberAccessExpressionSyntax member && member.Name == name) && HasVisibleFactory(name, name);

    private static SeparatedSyntaxList<ParameterSyntax>? MapParameters(LambdaExpressionSyntax lambda)
        => lambda switch
        {
            SimpleLambdaExpressionSyntax simple => SyntaxFactory.SingletonSeparatedList(simple.Parameter),
            ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters: { Count: >= 1 and <= 8 } parameters } =>
                parameters,
            _ => null
        };

    private PlanSyntaxInfo TupleOrSingleSyntax(SeparatedSyntaxList<ParameterSyntax> parameters, PlanForm form)
        => parameters.Count == 1
            ? ContinuationSyntax(parameters[0], form, PlanRole.Source)
            : new()
            {
                Form = form,
                Locals = new(
                    parameters.Select(parameter =>
                        Declare(parameter.Identifier, parameter.Identifier.ValueText, PlanRole.Source, 1)
                    ))
            };
}
