using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class PlanInspector
{
    private PlanOperationInfo? ReadValidate(
        InvocationExpressionSyntax call,
        LocationInfo site,
        SeparatedSyntaxList<ArgumentSyntax> args)
    {
        var binding = Model.GetSymbolInfo(call, CancellationToken);
        var method = binding.Symbol as IMethodSymbol;
        // A call whose steps come from factories that are still to be generated has candidates only.
        var operation = method ?? binding.CandidateSymbols.FirstOrDefault();
        if (Symbols.FindValidationFailedIn(operation?.ContainingAssembly) is not { } error)
        {
            return null;
        }

        return new ValidateOperationInfo(
            site,
            ReadBranches(args),
            ReadTupleType(method, call.SpanStart),
            ErrorTypeInfo.From(error, Model.Compilation));
    }
}
