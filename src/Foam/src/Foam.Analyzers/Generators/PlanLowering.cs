using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Emits the executable tree and keeps copied code in its authored lexical scope.
/// </summary>
internal sealed partial class PlanLowering(
    RecordGenerationInfo record,
    PlanNodeSourceInfo source,
    PlanNodeSemanticsInfo semantics)
{
    internal const string Factory = "global::Foam.PlanNode";
    internal const string Unit = "global::Foam.Unit";
    internal const string FailureType = "global::Foam.Failure";
    private const string Scope = "global::Foam.Scope";
    internal const string Hidden = "[global::System.Diagnostics.StackTraceHidden]";
    internal const string EditorBrowsableNever =
        "[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]";

    private readonly SourceText _text = SourceText.From(source.Method);
    private readonly UniqueNames _names = new(new HashSet<string>(source.MemberNames, StringComparer.Ordinal));
    private readonly HashSet<string> _variableNames = [with(StringComparer.Ordinal)];
    private readonly List<string> _variables = [];
    private readonly List<PlanHelperInfo> _helpers = [];
    private int _sourceUnionCount;
    private readonly List<LoweredNode> _nodes = [];
    private readonly Dictionary<StepIdentityInfo, TextSpan> _links = [];
    private PlanNodeRejectionInfo? _rejection;

    private string Owner
        => record.Shape.PrivateCompositionOwner is null
            ? CSharpIdentifier.Escape(record.Contract.Name) + record.Shape.TypeParameters
            : PrivateCompositionNames.Type(record.Contract.Name) + record.Shape.TypeParameters;

    private string? HelperTypeParameters
        => record.Shape.PrivateCompositionOwner is null ? null : record.Shape.TypeParameters;

    private string HelperConstraints
        => record.Shape.PrivateCompositionOwner is null ? "" : record.Shape.TypeParameterConstraints;

    private string HelperPrefix
        => PrivateCompositionNames.HelperPrefix(
            record.Shape.PrivateCompositionOwner is null ? "Execute" : record.Contract.Name);

    private string UniquePlanMemberName(string name)
        => UniqueName(record.Shape.PrivateCompositionOwner is null ? name : name + "_" + HelperPrefix);

    public static PlanNodeEmissionDraftInfo Draft(
        RecordGenerationInfo record,
        PlanNodeSourceInfo source,
        PlanNodeSemanticsInfo semantics,
        CallNumbering? numbering)
    {
        var writer = new PlanLowering(record, source, semantics);
        if (semantics.Rejection is { } known)
        {
            writer._rejection = new(known.Reason, known.Site is { } site ? writer.ReadLocation(site) : null)
            {
                Detail = known.Detail
            };
        }
        var model = writer._rejection is null ? writer.Lower(semantics.Plan, numbering?.Calls) : null;
        var text = model is null ? null : BuildSource(model);
        if (text is not null)
        {
            var aliases = semantics.ExternAliases;
            if (record.Shape.ExternAliases.Count != 0)
            {
                aliases = new(aliases.Concat(record.Shape.ExternAliases).Distinct(StringComparer.Ordinal));
            }
            text = GeneratedAliasMap.Apply(text, aliases, CancellationToken.None);
        }
        var step = record.Contract.Identity;
        if (text is null)
        {
            var rejection =
                writer._rejection ?? new PlanNodeRejectionInfo("no liftable composition", writer.ReadLocation(default));
            return new(
                new(step, null, rejection)
                {
                    RejectedText = Reject(record, rejection),
                    BindingErrors = record.BindingErrors
                },
                default);
        }
        return new(
            new(step, text) { RejectedText = Reject(record), BindingErrors = record.BindingErrors },
            new(writer._links.Select(link => new PlanNodeLinkInfo(link.Key, writer.ReadLocation(link.Value)))));
    }

    private static string BuildSource(PlanFileInfo model)
    {
        using var builder = new PlanFileBuilder(model);
        return builder.Build(CancellationToken.None);
    }

    public static void Publish(SourceProductionContext context, PlanNodeEmissionInfo emission, string hint)
    {
        if ((emission.Text ?? emission.RejectedText) is { } text)
        {
            context.AddSource(hint, SourceText.From(text, Encoding.UTF8));
        }
    }

    public static string Reject(RecordGenerationInfo record, PlanNodeRejectionInfo? rejection = null)
    {
        // Keep the declaration available for existing semantic checks. A rejected build has
        // no node and no link target, and the generator reports an error at the source.
        var owner =
            record.Shape.PrivateCompositionOwner
            ?? CSharpIdentifier.Escape(record.Contract.Name) + record.Shape.TypeParameters;
        using var builder = new RejectedPlanFileBuilder(record, owner, rejection);
        return builder.Build(CancellationToken.None);
    }

    private LocationInfo ReadLocation(TextSpan span)
    {
        var authored = _text.Lines.GetLinePositionSpan(span);
        var start = semantics.PhysicalStart;
        return new(
            source.OriginalPath ?? source.Path,
            new TextSpan(source.Start + span.Start, span.Length),
            new LinePositionSpan(Offset(authored.Start), Offset(authored.End)));

        LinePosition Offset(LinePosition position)
            => new(start.Line + position.Line, position.Character + (position.Line == 0 ? start.Character : 0));
    }

    internal PlanFileInfo? Lower(PlanOperationInfo root, EquatableArray<NumberedCall>? privateCallNumbers = null)
    {
        var result = record.Contract.Value;
        CheckBody();
        _callNumbers = privateCallNumbers is { } numbers
            ? numbers.ToDictionary(static call => call.Site, static call => call.Number)
            : NumberCalls(root);
        var node = _rejection is null ? Lower(root, result, []) : null;
        if (node is null || _rejection is not null)
        {
            return null;
        }

        // Qualified step types may use a reference alias not declared by the authored file.
        var aliases = ReadExternAliases(root);
        var directives = aliases
            .OrderBy(static alias => alias, StringComparer.Ordinal)
            .Where(alias => !source.ExternAliasNames.Contains(alias))
            .Select(static alias => $"extern alias {alias};")
            .ToImmutableArray();
        var compiled = LowerMethod(node);
        var printer = new NodeFactoryPrinter(Owner);
        return new(record, source, Owner, node)
        {
            ExternAliases = directives,
            Variables = _variables.ToImmutableArray(),
            Statements = _nodes.Select(printer.Print).ToImmutableArray(),
            Helpers = _helpers.ToImmutableArray(),
            AssumeMethod = _assumeMethod,
            BindMethod = _bindMethod,
            CompiledStatements = compiled.Statements,
            CompiledMembers = compiled.Members,
            CompiledSiteFields = compiled.SiteFields
        };
    }

    private HashSet<string> ReadExternAliases(PlanOperationInfo node)
    {
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        SortedSet<string>? errorAliases = null;
        Collect(node);
        if (errorAliases is not null)
        {
            aliases.UnionWith(errorAliases);
        }
        return aliases;

        void Collect(PlanOperationInfo current)
        {
            if (current.Call?.ExternAlias is { } alias
                && current.CallTarget is { StepType: not null })
            {
                aliases.Add(alias);
            }
            foreach (var error in current.SourceErrors)
            {
                GeneratedAliasMap.Collect(error, ref errorAliases);
            }
            foreach (var child in current.FlowChildren)
            {
                Collect(child);
            }
        }
    }

    private void CheckBody()
    {
        if (source.DirectiveOrErrorSpan is { } obstacle)
        {
            _rejection = new("method syntax or directives", ReadLocation(obstacle));
        }
        else if (source.StatementsBeforeReturnSpan is { } statement)
        {
            _rejection = new("statements before return", ReadLocation(statement));
        }
    }

    private LoweredNode? Lower(PlanOperationInfo node, string type, IReadOnlyList<Slot> scope)
    {
        var lowered = node.Accept(this, new(type, scope));
        if (lowered is null)
        {
            var span = node.Site is { Start: >= 0, Length: > 0 } expression
                ? new TextSpan(expression.Start, expression.Length)
                : source.NameSpan;
            if (node.FlowKind is Bind or Do && node.FlowChildren.Count == 2)
            {
                RejectComputedValue(node.FlowChildren[0]);
            }
            if (FindUntyped(node)
                is
                {
                    FlowKind: Ok,
                    ExpressionOperands: { TypeArgumentCount: 0, Arguments: { Count: 1 } arguments } ok
                })
            {
                _rejection ??= new("unresolved Ok argument", ReadLocation(ok.Expression.Span))
                {
                    Detail = $"Flow.Ok<T>({_text.ToString(arguments[0].Span)})"
                };
            }

            _rejection ??= new(Reason(node), ReadLocation(span));
        }
        return lowered;
    }

    private ScopedCompute FailureFunction(
        PlanOperationInfo node,
        string operation,
        string name,
        IReadOnlyList<Slot> scope,
        OperandInfo failure)
    {
        WriteErrorType("Failure", node.OperationType, failure.Span);
        return Function(new(operation, name, FailureType), scope, failure);
    }

    private void WriteErrorType(string kind, string? type, TextSpan site)
    {
        if (type is null)
        {
            return;
        }
        // The return type preserves the symbol the plan used without evaluating the authored expression again.
        var helper = UniquePlanMemberName(
            $"__FoamErrorType_{kind}_{_helpers.Count.ToString(CultureInfo.InvariantCulture)}");
        var span = _text.Lines.GetLinePositionSpan(site);
        _helpers.Add(
            new(
                $"private static {type} {helper}{HelperTypeParameters}(){HelperConstraints}",
                DirectiveSpan(span, inclusiveEnd: true),
                "default!"));
    }

    private LoweredNode Scalar(
        HelperName name,
        IReadOnlyList<Slot> scope,
        OperandInfo operand,
        LocationInfo? location,
        ExpressionAffixes affixes = default)
        => AddScalar(name.Type, Function(name, scope, operand, affixes), location);

    private ExpressionAffixes OkBoundary(string type, OperandInfo value)
    {
        // Keep mapped delegate warnings except where Execute already warns at the result boundary.
        if ((value.Flags & OperandFlags.AnonymousFunction) != 0 || value.IsDelegateMethodGroup)
        {
            return ResultBoundary(type, value.Flags);
        }

        // Unlike Ok's argument, the helper's return also converts to the plan slot's type.
        var isValueLiteral =
            (value.Flags & (OperandFlags.Literal | OperandFlags.NullOrDefaultLiteral)) == OperandFlags.Literal;
        return source.WarningsEnabled && (value.Flags & OperandFlags.SuppressedNull) == 0 && !isValueLiteral
            ? new("((", "))!")
            : ResultBoundary(type, value.Flags);
    }

    private ExpressionAffixes ResultBoundary(string type, OperandFlags flags)
        // Execute's authored conversion supplies the warning. Do not repeat it
        // as a return warning on the equivalent generated helper.
        => type == record.Contract.Value
        && !type.EndsWith("?", StringComparison.Ordinal)
        && record.Contract.ResultType is { IsReferenceType: true } or { IsTypeParameter: true }
        && source.WarningsEnabled
        && (flags & (OperandFlags.Block | OperandFlags.SuppressedNull)) == 0
            ? new("((", "))!")
            : default;

    private ScopedCompute Function(
        HelperName name,
        IReadOnlyList<Slot> scope,
        OperandInfo operand,
        ExpressionAffixes affixes = default,
        string? rewritten = null)
    {
        var reads = Reads(operand.Span, scope);
        return Helper(name, operand, reads, affixes, rewritten);
    }

    private LoweredNode? Projection(
        HelperName name,
        IReadOnlyList<Slot> scope,
        OperandInfo operand,
        LocationInfo? location,
        ExpressionAffixes affixes,
        bool nullableBlockReturn = false)
    {
        var reads = Reads(operand.Span, scope);
        // A direct read of a slot of the same type converts nothing and needs no helper.
        if (reads.Length == 1
            && reads[0].Type == name.Type
            && (operand.Flags & OperandFlags.Identifier) != 0)
        {
            return AddScalar(name.Type, Compute(Read(reads[0]), reads[0]), location);
        }
        // Widen only the generated signature, not the copied text or the plan slot.
        var helperName = nullableBlockReturn ? name with { Type = name.Type + "?" } : name;
        var compute = Helper(helperName, operand, reads, affixes, suffix: nullableBlockReturn ? "!" : "");
        return AddScalar(name.Type, compute, location);
    }

    // The slot of the variable that the expression names, when it is nothing but that name.
    private Slot? FindSlot(TextSpan expression, IReadOnlyList<Slot> scope)
    {
        foreach (var reference in source.References)
        {
            if (reference.Identifier == expression)
            {
                return scope.LastOrDefault(slot => slot.Declaration == reference.Declaration);
            }
        }
        return null;
    }

    // A copy takes the variables that its identifiers depend on, matched by declaration and never by name.
    // A declaration is copied too unless it lies outside the expression or in a replaced part of it. A
    // required variable that no slot holds cannot reach the copy, where its name would mean something else or
    // nothing. Restating the condition that declares a variable gives a name without a value its meaning.
    private Slot[] Reads(TextSpan expression, IReadOnlyList<Slot> scope, IReadOnlyList<TextSpan>? replaced = null)
    {
        var declarations = new HashSet<int>();
        foreach (var reference in source.References)
        {
            var (identifier, name, declaration) = reference;
            if (!expression.Contains(identifier.Start)
                || expression.Contains(declaration) && !IsReplaced(declaration))
            {
                continue;
            }

            if (scope.Any(slot => slot.Declaration == declaration))
            {
                declarations.Add(declaration);
            }
            else if ((reference.IsRequired || reference.NeedsDeclaration && !IsRestated(declaration))
                && !IsReplaced(identifier.Start))
            {
                _rejection ??= new("value outside the copy", ReadLocation(identifier)) { Detail = name };
            }
        }

        var reads = new List<Slot>();
        for (var index = scope.Count - 1; index >= 0; index--)
        {
            if (declarations.Remove(scope[index].Declaration))
            {
                reads.Add(scope[index]);
            }
        }
        reads.Reverse();
        return reads.ToArray();

        bool IsReplaced(int position) => replaced?.Any(span => span.Contains(position)) == true;

        bool IsRestated(int declaration)
            => EnclosingBranches(expression)
                .Any(branch => branch.Variables.Any(variable => variable.Identifier.Start == declaration));
    }

    // A copy is one method, where a parameter and a local cannot have the same name. The authored code can
    // read the one next to the other when a lambda or a query clause lies between their declarations.
    private void RejectHiddenVariable(
        OperandInfo copy,
        IReadOnlyList<Slot> parameters,
        IReadOnlyList<TextSpan>? replaced = null)
    {
        // The parameters of the copy stay outside a lambda that is the whole copy.
        if ((copy.Flags & OperandFlags.AnonymousFunction) != 0)
        {
            return;
        }

        foreach (var local in copy.Declarations)
        {
            if (local is { ConflictsWithParameter: true, IsInQueryLambda: false }
                && parameters.Any(parameter => parameter.Name.TrimStart('@') == local.Name)
                && replaced?.Any(span => span.Contains(local.Identifier.Start)) != true)
            {
                _rejection ??= new("expression hides slot", ReadLocation(local.Identifier)) { Detail = local.Name };
            }
        }
    }

    internal static string Read(Slot slot) => $"scope.Get({slot.Field}){slot.Item}";

    // A dynamic argument would bind the call of the helper at run time and make its result dynamic too.
    private string ReadArgument(Slot slot) => IsDynamic(slot) ? $"(object){Read(slot)}" : Read(slot);

    private bool IsDynamic(Slot slot) => slot.IsDynamic || FindDynamicVariable(slot.Declaration).IsDynamic;

    private string DeclareCopy(Slot slot)
        => $"{FindDynamicVariable(slot.Declaration).ParameterType ?? (IsDynamic(slot) ? "dynamic" : slot.Type)} {slot.Name}";

    private DynamicVariableInfo FindDynamicVariable(int declaration)
        => semantics.DynamicVariables.FirstOrDefault(variable => variable.Declaration == declaration);

    private ScopedCompute ComputeHelper(string helper, Slot[] reads, int[] inputs, string suffix = "")
        => ComputeHelperCall(helper, reads, inputs, reads.Select(ReadArgument), suffix);

    private ScopedCompute ComputeHelperCall(
        string helper,
        Slot[] reads,
        int[] inputs,
        IEnumerable<string> arguments,
        string suffix = "")
    {
        var receiver = ScopedCompute.Receiver;
        if (record.Shape.PrivateCompositionOwner is not null)
        {
            receiver += "__FoamOwner.";
            arguments = arguments.Concat(
                inputs.Select(static index => ScopedCompute.Receiver + PrivateCompositionNames.InputField(index)));
        }
        return Compute($"{receiver}{helper}{HelperTypeParameters}({string.Join(", ", arguments)}){suffix}", reads) with
        {
            UsesReceiver = true,
            ReadsPrivateInputs = inputs.Length != 0
        };
    }

    private int[] PrivateInputs(
        OperandInfo operand,
        IReadOnlyList<Slot> parameters,
        out string? nullFacts,
        IReadOnlyList<TextSpan>? replaced = null,
        IReadOnlyDictionary<int, int>? copiedOffsets = null)
    {
        if (record.Shape.PrivateCompositionOwner is null || record.Contract.Inputs.Count == 0)
        {
            nullFacts = NullFacts(operand, parameters);
            return [];
        }

        var inputNames = new HashSet<string>(
            source
                .ParameterReferences.Where(reference =>
                    operand.Span.Contains(reference.Span) && !IsRemoved(reference.Span)
                )
                .Select(reference => record.Contract.Inputs[reference.Input].Name),
            StringComparer.Ordinal);
        var hidden = new HashSet<string>(
            parameters.Select(static slot => slot.Name.TrimStart('@')),
            StringComparer.Ordinal);
        foreach (var local in operand.Declarations)
        {
            if (local is { ConflictsWithParameter: true, IsInQueryLambda: false }
                && !IsRemoved(local.Identifier))
            {
                if (inputNames.Contains(local.Name))
                {
                    _rejection ??= new("expression hides slot", ReadLocation(local.Identifier)) { Detail = local.Name };
                }
                hidden.Add(local.Name);
            }
        }
        inputNames.ExceptWith(hidden);
        nullFacts = NullFacts(operand, parameters, hidden, inputNames);
        return
        [
            .. Enumerable
                .Range(0, record.Contract.Inputs.Count)
                .Where(index => !hidden.Contains(record.Contract.Inputs[index].Name))
        ];

        bool IsRemoved(TextSpan site)
            => replaced?.Any(span => span.Contains(site) && copiedOffsets?.ContainsKey(span.Start) != true) == true;
    }

    private string HelperParameters(IEnumerable<string> parameters, int[] inputs)
        => string.Join(
            ", ",
            inputs.Length == 0
                ? parameters
                : parameters.Concat(
                    inputs.Select(index =>
                    {
                        var input = record.Contract.Inputs[index];
                        return $"{input.Type} {CSharpIdentifier.Escape(input.Name)}";
                    })));

    private string Delegate(string body) => $"{Hidden} static (ref {Owner} self, {Scope} scope) => {body}";

    private ScopedCompute Compute(string body, params Slot[] reads) => new(body, Delegate(body), reads);

    private ScopedCompute Helper(
        HelperName name,
        OperandInfo operand,
        Slot[] reads,
        ExpressionAffixes affixes = default,
        string? rewritten = null,
        string suffix = "")
    {
        RejectHiddenVariable(operand, reads);
        var helper = UniqueName(HelperPrefix + name.Operation + "_" + ShortName(name.Name));
        var inputs = PrivateInputs(operand, reads, out var nullFacts);
        var parameters = HelperParameters(reads.Select(DeclareCopy), inputs);
        var span = _text.Lines.GetLinePositionSpan(operand.Span);
        var declaration = $"private {name.Type} {helper}{HelperTypeParameters}({parameters}){HelperConstraints}";
        var directive = DirectiveSpan(span, inclusiveEnd: true);
        var body = affixes.Prefix + (rewritten ?? _text.ToString(operand.Span)) + affixes.Suffix;
        _helpers.Add(
            (operand.Flags & OperandFlags.Block) != 0
                ? new PlanHelperInfo.Block(declaration, directive, body) { NullFacts = nullFacts }
                : new PlanHelperInfo(declaration, directive, body)
                {
                    ExpressionOffset = affixes.Prefix?.Length ?? 0,
                    NullFacts = nullFacts
                });
        return ComputeHelper(helper, reads, inputs, suffix);
    }

    private string RewriteMappedCall(TextSpan span, TextChange[] changes, int firstTokenEnd)
    {
        foreach (var change in changes)
        {
            var line = _text.Lines.GetLineFromPosition(change.Span.Start);
            if (change.NewText!.Length > change.Span.Length || change.Span.End > line.End)
            {
                return RewriteMappedExpression(span, changes, firstTokenEnd);
            }
        }

        // Keep both endpoints of a call diagnostic in one mapping. Padding also
        // leaves the columns of copied arguments after each replacement unchanged.
        var result = new StringBuilder(span.Length);
        var start = span.Start;
        foreach (var change in changes)
        {
            result.Append(_text.ToString(TextSpan.FromBounds(start, change.Span.Start)));
            result.Append(change.NewText).Append(' ', change.Span.Length - change.NewText!.Length);
            start = change.Span.End;
        }
        return result.Append(_text.ToString(TextSpan.FromBounds(start, span.End))).ToString();
    }

    // The end of the first token is given to map the whole expression instead of each part of it.
    private string RewriteMappedExpression(
        TextSpan span,
        IEnumerable<TextChange> changes,
        int? firstTokenEnd = null,
        IReadOnlyDictionary<int, int>? copiedOffsets = null)
    {
        // A generated replacement can have a different width or line count. Start a
        // fresh mapping at the next authored token rather than shifting its location.
        var result = new StringBuilder();
        var file = LineDirectiveFile(source.Path);
        var start = span.Start;
        foreach (var change in changes)
        {
            Copy(change.Span.Start);
            if (change.Span.IsEmpty)
            {
                result.Append("\n#line hidden\n");
            }
            else
            {
                // A diagnostic on the replacement itself refers to the entire authored operand.
                var offset =
                    copiedOffsets?.TryGetValue(change.Span.Start, out var prefix) == true
                        ? prefix
                        : change.NewText!.Length + 1;
                var mapped = firstTokenEnd is not null && change.Span.Start == span.Start ? span : change.Span;
                Map(mapped, offset);
            }
            result.Append(change.NewText);
            start = change.Span.End;
        }
        Copy(span.End);
        return result.ToString();

        void Copy(int end)
        {
            while (end > start && _text[end - 1] is ' ' or '\t')
            {
                end--;
            }
            if (start == end)
            {
                return;
            }

            var part = TextSpan.FromBounds(start, end);
            if (firstTokenEnd is { } tokenEnd && start == span.Start)
            {
                // Roslyn maps any span starting before the offset to the entire
                // authored span, even when its end is in a later segment.
                Map(span, 1);
                // Compensate for the offset after the first token. Roslyn cannot
                // distinguish a diagnostic on that token from the whole call.
                if (tokenEnd < end)
                {
                    result
                        .Append(_text.ToString(TextSpan.FromBounds(start, tokenEnd)))
                        .Append(' ')
                        .Append(_text.ToString(TextSpan.FromBounds(tokenEnd, end)));
                    return;
                }
            }
            else
            {
                Map(part, null);
            }
            result.Append(_text.ToString(part));
        }

        void Map(TextSpan part, int? offset)
        {
            // Before an offset, Roslyn uses the directive's inclusive end.
            result.Append("\n#line ").Append(DirectiveSpan(_text.Lines.GetLinePositionSpan(part), offset.HasValue));
            if (offset is { } column)
            {
                result.Append(' ').Append(column.ToString(CultureInfo.InvariantCulture));
            }
            result.Append(" \"").Append(file).Append("\"\n");
        }
    }

    private string UniqueName(string name) => _names.Take(name);

    /// <summary>
    /// Returns the unquoted file name used in a generated line directive.
    /// </summary>
    internal static string LineDirectiveFile(string path)
        // A line directive takes a raw file name, not a C# string literal.
        => path.Length == 0
            ? "Steps.cs"
            : path.Replace('"', '_')
                .Replace('\r', '_')
                .Replace('\n', '_')
                .Replace('\u0085', '_')
                .Replace('\u2028', '_')
                .Replace('\u2029', '_');

    private string DirectiveSpan(LinePositionSpan span, bool inclusiveEnd = false)
        => $"{Coordinate(span.Start)}-{Coordinate(span.End, inclusiveEnd)}";

    private string Coordinate(LinePosition position, bool inclusiveEnd = false)
    {
        var original = Original(position);
        return "("
            + (original.Line + 1).ToString(CultureInfo.InvariantCulture)
            + ","
            + (inclusiveEnd ? original.Character : original.Character + 1).ToString(CultureInfo.InvariantCulture)
            + ")";
    }

    private LinePosition Original(LinePosition position)
        => new(source.Line + position.Line, position.Character + (position.Line == 0 ? source.Column : 0));

    private Slot Parameter(string name, string type, LocationInfo? location)
    {
        var authoredName = name.TrimStart('@');
        var field = "Variable_" + SyntaxFactory.ParseToken(name).ValueText;
        while (!_variableNames.Add(field))
        {
            field += "_";
        }
        _variables.Add(
            $"internal static readonly global::Foam.ParameterNode<{type}> {field} = "
                + $"{Factory}.Parameter<{type}>({Literal(authoredName)}, {Location(location)});");
        return new(name, type, "__FoamPlanHolder." + field);
    }

    private LoweredNode Add(LoweredNode node)
    {
        var added = node with { Index = _nodes.Count };
        _nodes.Add(added);
        return added;
    }

    private void RejectComputedValue(PlanOperationInfo node)
    {
        // A wrapper has no type because of the value it wraps.
        while (node is { FlowKind: Wrapper, FlowChildren.Count: 1, ComputedType: null })
        {
            node = node.FlowChildren[0];
        }
        while (node.ComputedType is { Rejection: { } reason } && node.Site is { } site)
        {
            if (node is { FlowKind: Fallback, Form: PlanForm.OrElse or PlanForm.OrElseStep or PlanForm.WholeMapError })
            {
                node = node.FlowChildren[0];
                continue;
            }

            _rejection ??= new(reason, ReadLocation(new(site.Start, site.Length)));
            return;
        }
    }

    // The first operation below the node that has no type. The ones that read its value cannot be written without it.
    private PlanOperationInfo? FindUntyped(PlanOperationInfo node)
    {
        foreach (var child in node.FlowChildren)
        {
            if (FindUntyped(child) is { } untyped)
            {
                return untyped;
            }
            // A query clause and a failure never have a type.
            if (child is not (QueryClauseOperationInfo or FailOperationInfo) && ValueType(child) is null)
            {
                return child;
            }
        }
        return null;
    }

    private string Reason(PlanOperationInfo node)
        => node.CallTarget is { Rejection: { } reason }
            ? reason
            : node.FlowKind switch
            {
                Unknown when node.Rejection is { } authored => authored,
                Unknown => "unrecognised expression",
                Call when node.Call is null => "unbound call",
                _ => "unsupported "
                    + node.FlowKind
                    + (
                        node.Form is null
                            ? ""
                            : "/"
                                + (
                                    node.Form == PlanForm.DynamicallyBuiltStep
                                        ? "dynamically built step"
                                        : node.Form.ToString()))
            };

    internal static string Location(LocationInfo? location)
        => location is { } value
            ? FormattableString.Invariant(
                $"new global::Foam.SourceLocation({Literal(value.Path)}, {value.Line}, {value.Column})")
            : "null";

    private static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

    internal static string Step(string valueType) => $"global::Foam.IStep<{valueType}>";

    private static string ShortName(string name)
    {
        var type = name.Split('<')[0].Split('.').Last();
        var clean = new string(type.Where(SyntaxFacts.IsIdentifierPartCharacter).ToArray());
        return clean.Length != 0 ? clean : "Value";
    }

    private readonly record struct HelperName(string Operation, string Name, string Type);

    private readonly record struct ExpressionAffixes(string Prefix, string Suffix);
}
