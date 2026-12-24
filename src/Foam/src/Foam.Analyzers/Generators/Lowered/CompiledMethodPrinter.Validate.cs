using System.Globalization;
using static Foam.Analyzers.Generators.PlanLowering;

namespace Foam.Analyzers.Generators;

internal sealed partial class CompiledMethodPrinter
{
    // The branches share one tuple local. A local for each branch would be unassigned for C# after a failure.
    public override string? VisitValidate(ValidateNode node)
    {
        var errors = Name("errors");
        var values = Name(_name ?? "values");
        CheckCancellation(_admission);
        // Declarations are inserted afterwards: they execute nothing, so they keep the admission check.
        var declarations = _statements.Count;
        var canFail = false;
        var canSucceed = true;
        var assigns = false;
        for (var i = 0; i < node.Branches.Length; i++)
        {
            var target = new FailureTarget(Name("failure"), Name("invalid"));
            var start = _statements.Count;
            var outer = _failure;
            _failure = failure => Jump(target, failure);
            var value = Visit(node.Branches[i].Body, Admission.Walk);
            _failure = outer;
            if (value is null)
            {
                return null;
            }

            if (value.Length == 0)
            {
                canSucceed = false;
            }
            else
            {
                assigns = true;
                Line($"{values}.Item{(i + 1).ToString(CultureInfo.InvariantCulture)} = {Use(value)};");
            }

            if (!target.Used)
            {
                continue;
            }

            canFail = true;
            _statements.Insert(start, new(Indent($"{FailureType} {target.Name};")));
            // A branch that cannot succeed ends in the jump to its failure, so nothing has to pass the label.
            var next = value.Length == 0 ? null : Name("next");
            if (next is not null)
            {
                Line($"goto {next};");
            }

            Line($"{target.Label}:");
            Line($"{errors}.Add({target.Name});");
            if (next is not null)
            {
                Line($"{next}:;");
            }
        }

        if (canFail)
        {
            _statements.Insert(declarations, new(Indent($"global::Foam.ValidationErrors {errors} = default;")));
            var failure = $"{errors}.ToFailure()";
            if (canSucceed)
            {
                Line($"if ({errors}.HasErrors)");
                OpenBlock();
                WriteFailure(failure);
                CloseBlock();
            }
            else
            {
                WriteFailure(failure);
            }
        }

        if (assigns)
        {
            _statements.Insert(declarations, new(Indent($"{node.Type} {values} = default;")));
        }

        return canSucceed ? values : "";
    }
}
