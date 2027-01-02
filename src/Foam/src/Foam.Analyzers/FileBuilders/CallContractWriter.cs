using System.Globalization;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.FileBuilders;

internal sealed class CallContractWriter(CodeWriter code)
{
    private bool _hasMembers;

    public void Write(PlanDependencyInfo dependencies, string? serviceKeys, string? stepType, string? leafPlan = null)
    {
        if (stepType is not null)
        {
            BeginMember("StepType");
            code.Write($"typeof({stepType})");
        }
        if (serviceKeys is not null)
        {
            BeginMember("Services");
            code.Write(serviceKeys);
        }
        if (leafPlan is not null)
        {
            BeginMember("LeafPlan");
            code.Write($"static () => {leafPlan}.Plan.Root");
        }
        if (dependencies.HasUnknownServices)
        {
            BeginMember("HasCompleteServices");
            code.Write("false");
        }
        WriteValues("RequiresResources", dependencies.RequiresResources);
        WriteValues("OptionalResources", dependencies.OptionalResources);
        WriteValues("ProvidesResources", dependencies.ProvidesResources);
        WriteValues("RequiresScope", dependencies.RequiresScope);
        WriteValues("EnsuresResult", dependencies.EnsuresResult);
        WriteValues("RequiresResult", dependencies.RequiresResult);
        if (dependencies.InputConditions.Count != 0)
        {
            BeginMember("InputConditions");
            code.Write("[");
            for (var i = 0; i < dependencies.InputConditions.Count; i++)
            {
                if (i != 0)
                {
                    code.Write(", ");
                }
                var input = dependencies.InputConditions[i];
                code.Write($"new({Literal(input.Input)}, ");
                WriteList(input.Requires);
                code.Write(", ");
                WriteList(input.Ensures);
                code.Write(")");
            }
            code.Write("]");
        }
        code.Write(_hasMembers ? " }" : "global::Foam.CallContract.Empty");
    }

    public static string FormatCall(
        PlanDependencyInfo dependencies,
        string? serviceOwner,
        string? stepType,
        bool hasLinkedPlan,
        string? leafPlan)
    {
        // The linked plan holds the actual call sites. An aggregate would go stale on rewrite.
        var unknown =
            !hasLinkedPlan
            && (dependencies.HasUnknownServices || serviceOwner is null && dependencies.Services.Count != 0);
        using var code = new CodeWriter();
        new CallContractWriter(code).Write(
            dependencies with { HasUnknownServices = unknown },
            serviceOwner is null ? null : $"{serviceOwner}.__FoamServiceContract.Types",
            stepType,
            leafPlan);
        return code.ToString();
    }

    public static string FormatChildDispatch(int index) => $"new() {{ DispatchedChildInput = {Index(index)} }}";

    public static string PrintLocation(LocationInfo source)
        => $"new({Literal(source.Path)}, {Index(source.Line)}, {Index(source.Column)})";

    private void WriteValues(string name, EquatableArray<string> values)
    {
        if (values.Count != 0)
        {
            BeginMember(name);
            WriteList(values);
        }
    }

    private void BeginMember(string name)
    {
        code.Write(_hasMembers ? ", " : "new() { ");
        code.Write(name + " = ");
        _hasMembers = true;
    }

    private void WriteList(EquatableArray<string> values)
    {
        code.Write("[");
        code.WriteSeparated(values.Select(Literal));
        code.Write("]");
    }

    private static string Index(int index) => index.ToString(CultureInfo.InvariantCulture);

    private static string Literal(string? value) => value is null ? "null" : SyntaxFactory.Literal(value).ToString();
}
