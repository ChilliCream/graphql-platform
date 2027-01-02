using Foam.Analyzers.Analysis;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private LoweredNode? PrepareResultCall(ResultCallOperationInfo node, PrepareSite site)
    {
        if (node.ExpressionOperands is not { Expression: var operand })
        {
            return null;
        }

        var (type, scope, next) = site;
        foreach (var error in node.DeclaredErrors)
        {
            WriteErrorType(PrivateResultMethods.ErrorWitness, error, operand.Span);
        }

        var compute = Function(new(PrivateResultMethods.CopyOperation, node.ItemType, node.ResultType), scope, operand);
        return Capture(
            scope,
            new(node.ResultType, node.MappedLocation),
            compute,
            (result, inner, _) => next.Apply(_ => ReadResult(result, type, node.MappedLocation), inner));
    }

    private LoweredNode ReadResult(Slot result, string type, LocationInfo? location)
    {
        var read = Read(result);
        var isOk = AddComputed("bool", Compute($"{read}.IsOk", result));
        var success = AddScalar(type, Compute($"{read}.Value", result), location);
        var failure = AddFailure(type, Compute($"{read}.Error", result), location);
        return AddConditional(type, isOk, (success, failure), location);
    }
}
