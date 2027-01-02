using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    // The branches of the lowered conditionals and switches with the tests that lead to them, by the start of the
    // condition or the switch keyword.
    private readonly Dictionary<int, EnclosingBranch[]> _branches = [];
    private string? _assumeMethod;
    private string? _bindMethod;

    private void AddBranches(ConditionalOperandsInfo conditional, IReadOnlyList<Slot> scope)
    {
        var condition = conditional.Condition.Span;
        var whenTrue = new EnclosingBranch(conditional.WhenTrue, Reads(condition, scope))
        {
            Tests = [condition],
            // The assumption takes a bool, which operator true does not give. A call with a dynamic argument binds at
            // run time, so the compiler emits it despite its attribute.
            ConvertsToBool = conditional.IsDynamic || conditional.UsesTrueOperator,
            Variables = [.. conditional.Variables],
            Uses = [.. conditional.Uses],
            Holds = true
        };
        _branches[condition.Start] = [whenTrue, whenTrue with { Branch = conditional.WhenFalse, Holds = false }];
    }

    // An arm runs when its test holds and those of the arms before it do not.
    private void AddBranches(SwitchOperandsInfo match, IReadOnlyList<Slot> scope)
    {
        var branches = new List<EnclosingBranch>();
        TextSpan? subject = match.UnwrappedSubject is null ? match.Subject.Span : null;
        for (var i = 0; i < match.Tests.Count; i++)
        {
            var test = match.Tests[i];
            if (test.IsEmpty && test.Before.Count == 0)
            {
                continue;
            }

            SwitchArmTestInfo[] tests = [.. test.Before.Select(earlier => match.Tests[earlier]), test];
            var statesPatterns = subject is not null || test.NeedsErrorPatterns;
            TextSpan[] spans = [.. tests.Select(item => statesPatterns ? item.Span : item.Guard)];
            var restated = subject is null ? spans : [subject.Value, .. spans];
            branches.Add(
                new(match.Results[i], [.. restated.SelectMany(span => Reads(span, scope)).Distinct()])
                {
                    IsSwitch = true,
                    Subject = subject,
                    StatesPatterns = statesPatterns,
                    Tests = spans,
                    Variables =
                    [
                        .. match.SubjectVariables,
                        .. tests.SelectMany((item, index) =>
                            item.Variables.Where(variable => spans[index].Contains(variable.Identifier))
                        )
                    ],
                    Uses =
                    [
                        .. subject is null ? default : match.SubjectUses,
                        .. tests.SelectMany((item, index) => item.Uses.Where(use => spans[index].Contains(use.Span)))
                    ],
                    Holds = true
                });
        }
        _branches[match.Keyword.Start] = [.. branches];
    }

    // A branch is copied away from its condition and loses the flow state C# derived from it.
    // State the condition again, in a call the compiler analyses but never emits, so that the
    // copied text stays as authored. Rewriting it would change what CallerArgumentExpression reads.
    private string? NullFacts(
        OperandInfo copy,
        IReadOnlyList<Slot> parameters,
        HashSet<string>? introduced = null,
        HashSet<string>? privateInputs = null)
    {
        var branches = EnclosingBranches(copy.Span);
        var neverRuns = semantics.UnreachedCode.Any(code => code.Contains(copy.Span));
        if (!copy.ContainsIdentifiers || branches.Count == 0 && !neverRuns)
        {
            return null;
        }

        var unreceived = FindUnreceivedVariables(copy.Span, branches, parameters);
        // Without null checks, only a name that no member gives a meaning needs the statement.
        if (!source.WarningsEnabled && unreceived.All(source.MemberNames.Contains))
        {
            return null;
        }

        var declared = copy
            .Declarations.Where(static item => item.ConflictsWithParameter)
            .Select(static item => item.Name);
        return NullFacts(
            branches,
            copy.Names.Concat(copy.OtherNames),
            parameters,
            declared,
            FindSharedLocals(copy),
            unreceived,
            neverRuns,
            introduced,
            privateInputs);
    }

    // The locals of the copy that are in scope where the statement stands. An authored block nests below the statement,
    // and a lambda keeps its variables to itself.
    private static IEnumerable<string> FindSharedLocals(OperandInfo copy)
        => (copy.Flags & (OperandFlags.Block | OperandFlags.AnonymousFunction)) != 0
            ? []
            : copy.Declarations.Where(item => item.Scope.Contains(copy.Span)).Select(static item => item.Name);

    // The condition variables that a copy only names, or reads where it never runs. No parameter gives it their
    // value, so the restated condition has to declare them.
    private HashSet<string> FindUnreceivedVariables(
        TextSpan copy,
        List<EnclosingBranch> branches,
        IReadOnlyList<Slot> parameters)
        => [
            .. source
                .References.Where(reference =>
                    copy.Contains(reference.Identifier.Start)
                    && !reference.NamesType
                    && !parameters.Any(parameter => parameter.Declaration == reference.Declaration)
                    && branches.Any(branch =>
                        branch.Variables.Any(variable => variable.Identifier.Start == reference.Declaration)
                    )
                )
                .Select(static reference => reference.Name)
        ];

    // The inner condition may depend on the outer one, so the outer branch comes first.
    private List<EnclosingBranch> EnclosingBranches(TextSpan copy)
        => _branches
            .Values.SelectMany(static branches => branches)
            .Where(branch => branch.Branch.Contains(copy))
            .OrderByDescending(static branch => branch.Branch.Length)
            .ToList();

    private string? NullFacts(
        IReadOnlyList<EnclosingBranch> branches,
        IEnumerable<string> copiedNames,
        IReadOnlyList<Slot> parameters,
        IEnumerable<string> declared,
        IEnumerable<string> shared,
        IEnumerable<string> unreceived,
        bool neverRuns,
        HashSet<string>? introduced,
        HashSet<string>? privateInputs)
    {
        var taken = new HashSet<string>(
            parameters.Select(static parameter => parameter.Name.TrimStart('@')),
            StringComparer.Ordinal);
        if (privateInputs is not null)
        {
            taken.UnionWith(privateInputs);
        }

        // The names that mean a variable of the copy where the statement stands.
        var hidden = new HashSet<string>(taken, StringComparer.Ordinal);
        hidden.UnionWith(shared);
        taken.UnionWith(declared);

        var copied = new HashSet<string>(copiedNames, StringComparer.Ordinal);
        // A condition narrows nothing in a copy that shares no variable or member name with it. An outer
        // one can reach the copy through an inner one, so decide from the innermost branch outward.
        var stated = new Stack<EnclosingBranch>();
        foreach (var item in branches.Reverse())
        {
            var names = ReadNarrowedNames(item).ToList();
            if (names.Any(copied.Contains))
            {
                stated.Push(item);
                copied.UnionWith(names);
            }
        }
        var text = "";
        var facts = new List<(string Locals, string Condition, bool Holds, string Binds)>();
        // The local that stands for a variable, by the declaration of the variable.
        var earlier = new Dictionary<int, string>();
        // Names that a condition reads as they are, which a local of a later one would capture.
        var bare = new HashSet<string>(StringComparer.Ordinal);
        foreach (var branch in stated)
        {
            if (NullFact(branch, parameters, taken, hidden, bare, earlier, privateInputs) is { } fact)
            {
                text += fact.Locals;
                facts.Add(fact);
            }
        }
        if (facts.Count == 0 && !neverRuns)
        {
            return null;
        }

        introduced?.UnionWith(earlier.Values);
        _assumeMethod ??= UniquePlanMemberName("__FoamAssume");
        if (facts.Count != 0)
        {
            text += StateFacts(facts);
        }
        if (neverRuns)
        {
            // C# checks neither assignments nor null values in the authored branch. It ignores the calls above when
            // it checks assignments, and a false assumption ends the null checks of the copy.
            var assigned = unreceived.Where(earlier.ContainsValue);
            text += string.Concat(assigned.Select(static name => $"{CSharpIdentifier.Escape(name)} = default!;\n"));
            text += $"{_assumeMethod}(false);\n";
        }
        return text;
    }

    private string StateFacts(List<(string Locals, string Condition, bool Holds, string Binds)> facts)
    {
        // One call states them all: a variable that a condition declares is only definitely assigned
        // for a later condition within the same expression.
        var argument =
            facts.Count == 1 && facts[0] is { Holds: true, Binds: "" }
                ? facts[0].Condition
                : string.Join(
                    " && ",
                    facts.Select(static fact => $"{(fact.Holds ? "" : "!")}({fact.Condition}){fact.Binds}"));
        return $"{_assumeMethod}({argument});\n";
    }

    private IEnumerable<string> ReadNarrowedNames(EnclosingBranch branch)
        => source
            .ConditionNames.Where(item => item.Name is not null && branch.IsTested(item.Start))
            .Select(static item => item.Name!)
            .Concat(branch.Variables.Select(static variable => variable.Name));

    // A variable keeps its authored name unless it is taken. The names of this fact are then taken too,
    // and a later fact reads the same variable through them.
    private (string Locals, string Condition, bool Holds, string Binds)? NullFact(
        EnclosingBranch enclosing,
        IReadOnlyList<Slot> parameters,
        HashSet<string> taken,
        HashSet<string> hidden,
        HashSet<string> bare,
        Dictionary<int, string> earlier,
        HashSet<string>? privateInputs)
    {
        var reads = enclosing.Reads;
        // A query of the condition can declare the name of an outer variable again, so the name alone does not tell
        // which variable is read.
        var names = new Dictionary<int, string>();
        var changes = new List<TextChange>();
        var assignments = new List<string>();
        foreach (var declared in enclosing.Variables.GroupBy(static variable => variable.Name, StringComparer.Ordinal))
        {
            var name = declared.Key;
            var local = taken.Contains(name) || bare.Contains(name) ? Rename(name) : name;
            foreach (var declaration in declared)
            {
                names[declaration.Identifier.Start] = local;
                if (local == name)
                {
                    continue;
                }
                changes.Add(new(declaration.Identifier, local));

                // The branch reads a pattern or out variable through a parameter, which a renamed one does not narrow.
                if (declaration.IsPatternVariable
                    && parameters.LastOrDefault(item => item.Declaration == declaration.Identifier.Start)
                        is { } parameter)
                {
                    var assignment = $"{parameter.Name} = {local}";
                    assignments.Add(IsDynamic(parameter) ? $"(object)({assignment})" : assignment);
                }
            }
        }

        var locals = "";
        var typeNames = new HashSet<string>(StringComparer.Ordinal);
        var receivers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var use in enclosing.Uses)
        {
            var name = use.Name;
            if (privateInputs?.Contains(name) == true
                && source.ParameterReferences.Any(reference => reference.Span == use.Span))
            {
                continue;
            }

            var slot = reads.LastOrDefault(read => read.Name.TrimStart('@') == name);
            var parameter = parameters.LastOrDefault(item => item.Name.TrimStart('@') == name);
            var reference = source
                .References.Where(item => item.Identifier == use.Span)
                .Select(static item => (VariableReadInfo?)item)
                .FirstOrDefault();
            // A pattern can still name a variable in a nameof.
            if ((use.Flags & ConditionUseFlags.TypeName) != 0 && reference is not { NamesType: false })
            {
                typeNames.Add(name);
                // Beside an authored variable of its name, the type keeps its meaning wherever that variable is read.
                if (Qualifier(use) is null
                    || slot is not null && (parameter is null || parameter == slot))
                {
                    continue;
                }

                if (!hidden.Contains(name))
                {
                    bare.Add(name);
                    continue;
                }
                if (!Qualify(use))
                {
                    return null;
                }
                continue;
            }

            // Outside the scope of a variable, its name means a member, which keeps its name.
            var declaration = reference?.Declaration;
            if (declaration is null || !names.TryGetValue(declaration.Value, out var local))
            {
                // The branch reads the same value under this name, or the name is no variable of the scope
                // and nothing in the helper takes it.
                if (parameter == slot && (slot is not null || !taken.Contains(name)))
                {
                    if (slot is null)
                    {
                        bare.Add(name);
                    }
                    continue;
                }

                if (declaration is { } variable && earlier.TryGetValue(variable, out var held))
                {
                    local = held;
                }
                else if (slot is null)
                {
                    // The helper binds the name to another value, which leaves only a qualified member. A variable of an
                    // earlier condition does not: the name means the member, so that variable sits in a query.
                    if (!earlier.ContainsValue(name) && !Qualify(use))
                    {
                        return null;
                    }
                    continue;
                }
                else
                {
                    local = names[slot.Declaration] = taken.Contains(name) || bare.Contains(name) ? Rename(name) : name;
                    var value = slot.Type.EndsWith("?", StringComparison.Ordinal) ? "default" : "default!";
                    locals += $"{DeclareCopy(local == name ? slot : slot with { Name = local })} = {value};\n";
                }
            }
            if (local == name)
            {
                continue;
            }

            if ((use.Flags & ConditionUseFlags.Receiver) != 0)
            {
                // A variable named like its type also gives the static members, which a renamed one cannot.
                if ((slot ?? parameter)?.Type.TrimEnd('?') is { } type
                    && (
                        type.EndsWith("." + name, StringComparison.Ordinal)
                        || type.EndsWith("::" + name, StringComparison.Ordinal)))
                {
                    return null;
                }
                receivers.Add(name);
            }
            changes.Add(new(use.Span, KeepMemberName(use, local)));
        }
        if (receivers.Overlaps(typeNames))
        {
            return null;
        }

        var binds = "";
        if (assignments.Count != 0)
        {
            _bindMethod ??= UniquePlanMemberName("__FoamBind");
            binds = string.Concat(assignments.Select(assignment => $" && {_bindMethod}({assignment})"));
        }
        var text = Restate(enclosing.Tests[enclosing.Tests.Length - 1]);
        if (enclosing.IsSwitch)
        {
            // The copy has no value for the subject of an error switch.
            var pattern = enclosing.StatesPatterns ? "" : "_ ";
            var value =
                enclosing.Subject is { } subject ? Restate(subject)
                : enclosing.StatesPatterns ? "new object()" : "true";
            // The compiler takes from its own switch what the arm proves, because no other arm gives a value. A
            // variable of the arm ends with it.
            var others = enclosing.Tests.Take(enclosing.Tests.Length - 1);
            text =
                $"{value} switch {{ "
                + string.Concat(others.Select(test => $"{pattern}{Restate(test)} => throw null!, "))
                + $"{pattern}{text} => true{binds} }}";
            binds = "";
        }
        else if (enclosing.ConvertsToBool)
        {
            text = $"({text}) ? true : false";
        }
        taken.UnionWith(names.Values);
        foreach (var item in names)
        {
            earlier[item.Key] = item.Value;
        }
        return (locals, text, enclosing.Holds, binds);

        string Rename(string name)
        {
            var local = UniqueName("__foam_" + name);
            while (privateInputs?.Contains(local) == true)
            {
                local = UniqueName("__foam_" + name);
            }
            return local;
        }

        string Restate(TextSpan part)
            => _text
                .GetSubText(part)
                .WithChanges(
                    changes
                        .Where(change => part.Contains(change.Span))
                        .OrderBy(static change => change.Span.Start)
                        .Select(change => new TextChange(
                            new(change.Span.Start - part.Start, change.Span.Length),
                            change.NewText!)))
                .ToString();

        bool Qualify(ConditionUseInfo use)
        {
            var qualifier = Qualifier(use);
            // A variable named like the start of the qualifier would capture it, and `::` in an
            // interpolation reads as a format specifier.
            if (qualifier?.Split('.')[0] is not { Length: > 0 } start
                || start.Contains("::") && (use.Flags & ConditionUseFlags.Interpolated) != 0
                || taken.Contains(start)
                || reads.Any(read => read.Name.TrimStart('@') == start))
            {
                return false;
            }
            changes.Add(new(use.Span, KeepMemberName(use, qualifier + _text.ToString(use.Span))));
            return true;
        }
    }

    private string? Qualifier(ConditionUseInfo use)
        => source
            .ConditionNames.FirstOrDefault(item => item.Start == use.Span.Start && item.Qualifier is not null)
            .Qualifier;

    // An anonymous object member or a tuple element takes its name from a bare variable.
    private string KeepMemberName(ConditionUseInfo use, string local)
        => (use.Flags & ConditionUseFlags.AnonymousMember) != 0 ? $"{_text.ToString(use.Span)} = {local}"
        : (use.Flags & ConditionUseFlags.TupleElement) != 0 ? $"{_text.ToString(use.Span)}: {local}" : local;

    // A branch of a conditional or a switch with the authored tests that lead to it. The last test of a switch is the
    // one of the arm.
    private sealed record EnclosingBranch(TextSpan Branch, Slot[] Reads)
    {
        public bool IsSwitch { get; init; }

        // None for an error switch.
        public TextSpan? Subject { get; init; }

        // Whether the tests of a switch start with their patterns. Those of an error switch can be guards alone.
        public bool StatesPatterns { get; init; }

        public TextSpan[] Tests { get; init; } = [];

        public bool ConvertsToBool { get; init; }

        public ConditionVariableInfo[] Variables { get; init; } = [];

        public ConditionUseInfo[] Uses { get; init; } = [];

        // Whether the condition holds where the branch runs.
        public bool Holds { get; init; }

        public bool IsTested(int position)
            => Subject?.Contains(position) == true || Tests.Any(test => test.Contains(position));
    }
}
