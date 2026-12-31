using Foam.Analyzers.Binding;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class OperandTests
{
    private const string Chain = """
        using System;
        using Foam;

        [Step]
        public partial record Source
        {
            private Result<int> Execute() => Flow.Ok(1);
        }

        [Step]
        public partial record Caller(int Offset)
        {
            private IStep<int> Execute()
                => new Source()
                    .Then(x => Flow.Ok(x + Offset))
                    .Do<int, int>(x => Flow.Ok(x))
                    .Map(x => (x))
                    .Map(int (y) => { var total = y + Offset; total++; y++; return total + Math.Abs(value: y); })
                    .Map(z => (z, Offset).Item1);
        }
        """;

    [Fact]
    public void Inspect_Should_RecordOperands_When_AChainUsesThenDoAndMap()
    {
        // arrange
        const string tuple = """
            using Foam;

            [Step]
            public partial record Caller(int Offset)
            {
                private IStep<(int, int)> Execute() => Flow.Ok(1).Map(z => (z, Offset));
            }
            """;

        // act
        var (method, chain) = Inspect(Chain);
        var (tupleMethod, pair) = Inspect(tuple);

        // assert
        var last = chain;
        var block = Source(last);
        var expression = Source(block);
        var action = Source(expression);
        var then = Source(action);

        var first = then.AuthoredOperands!;
        Assert.Equal(("new Source()", OperandFlags.None, ""), Describe(method, first.Source));
        Assert.Equal(("Flow.Ok(x + Offset)", OperandFlags.None, "Flow,Offset,x"), Describe(method, first.Body!));
        Assert.Null(first.ActionType);
        Assert.Null(first.ReturnType);

        var second = action.AuthoredOperands!;
        Assert.Equal(("Flow.Ok(x)", OperandFlags.None, "Flow,x"), Describe(method, second.Body!));
        Assert.Equal("int", second.ActionType);

        var identifier = expression.AuthoredOperands!.Body!;
        Assert.Equal(("(x)", OperandFlags.Identifier, "x"), Describe(method, identifier));
        Assert.Empty(identifier.Declarations);

        var statements = block.AuthoredOperands!;
        var body = statements.Body!;
        Assert.Equal("int", statements.ReturnType);
        // Member names, argument names and the projection's own locals are not names it reads.
        Assert.Equal(
            (
                "{ var total = y + Offset; total++; y++; return total + Math.Abs(value: y); }",
                OperandFlags.Block,
                "Math,Offset,var,y"),
            Describe(method, body));
        var declaration = Assert.Single(body.Declarations);
        Assert.Equal(
            ("total", Text(method, body.Span), true),
            (declaration.Name, Text(method, declaration.Scope), declaration.ConflictsWithParameter));
        Assert.True(body.ContainsIdentifiers);

        Assert.Equal(
            ("(z, Offset).Item1", OperandFlags.None, "Offset,z"),
            Describe(method, last.AuthoredOperands!.Body!));
        Assert.Equal(
            ("(z, Offset)", OperandFlags.Tuple, "Offset,z"),
            Describe(tupleMethod, pair.AuthoredOperands!.Body!));
    }

    [Fact]
    public void Inspect_Should_RecordEqualOperands_When_TheMethodMoves()
    {
        // arrange
        var moved = Chain.Replace("private IStep<int> Execute()", "// moved\n    private IStep<int> Execute()");

        // act
        var (_, original) = Inspect(Chain);
        var (_, edited) = Inspect(moved);

        // assert
        Assert.NotEqual(original.Location, edited.Location);
        Assert.Equal(original.AuthoredOperands, edited.AuthoredOperands);
    }

    [Theory]
    [InlineData("Do((IStep<int>)new Source())", "int")]
    [InlineData("Do((Foam.IStep<string>)new Source())", "string")]
    [InlineData("Do(new Source())", null)]
    [InlineData("Then((IStep<int>)new Source())", null)]
    public void Inspect_Should_RecordTheActionType_When_DoNamesItWithACast(string call, string? expected)
    {
        // arrange
        var source = $$"""
            using Foam;

            [Step]
            public partial record Source
            {
                private Result<int> Execute() => Flow.Ok(1);
            }

            [Step]
            public partial record Caller
            {
                private IStep<int> Execute() => new Source().{{call}};
            }
            """;

        // act
        var (_, continuation) = Inspect(source);

        // assert
        Assert.Equal(expected, continuation.AuthoredOperands!.ActionType);
    }

    [Theory]
    [InlineData("((value!))", (int)OperandFlags.SuppressedNull)]
    [InlineData("null", (int)(OperandFlags.Literal | OperandFlags.NullOrDefaultLiteral))]
    [InlineData("(default)", (int)(OperandFlags.Literal | OperandFlags.NullOrDefaultLiteral))]
    [InlineData("1", (int)OperandFlags.Literal)]
    [InlineData("(x => x)", (int)OperandFlags.AnonymousFunction)]
    [InlineData("(left, right)", (int)OperandFlags.Tuple)]
    [InlineData("((left, right))", (int)OperandFlags.None)]
    public void ReadFlags_Should_DescribeTheExpression_When_ItIsWrapped(string expression, int expected)
    {
        // arrange
        var operand = SyntaxFactory.ParseExpression(expression);

        // act
        var flags = OperandInspector.ReadFlags(operand);

        // assert
        Assert.Equal((OperandFlags)expected, flags);
    }

    [Fact]
    public void Inspect_Should_RecordTheCallAndItsArguments_When_ACompositionIsACall()
    {
        // arrange
        const string source = """
            using Foam;

            [Step]
            public partial record Caller(int Offset)
            {
                private IStep<int> Execute()
                    => Get(Offset, value: other.Id, map.TryGetValue(key, out var found) ? found : 0, item => item.Length);
            }
            """;

        // act
        var (method, root) = InspectRoot(source);

        // assert
        var call = Assert.IsType<CallOperationInfo>(root);
        var operands = call.ExpressionOperands!;
        Assert.Equal("Get,Offset,found,item,key,map,other,value,var", string.Join(",", operands.Expression.Names));
        Assert.Equal("Id,Length,TryGetValue", string.Join(",", operands.Expression.OtherNames));
        Assert.True(operands.Expression.ContainsIdentifiers);
        Assert.Equal(
            [("found", true), ("item", false)],
            operands.Expression.Declarations.Select(item => (item.Name, item.ConflictsWithParameter)));
        Assert.True(operands.IsInvocation);
        Assert.Equal((0, null), (operands.TypeArgumentCount, operands.FirstTypeArgument));
        Assert.Equal("Get", FirstToken(method, operands));
        Assert.Equal(
            [
                ("Offset", OperandFlags.Identifier, "Offset"),
                ("other.Id", OperandFlags.None, "other"),
                ("map.TryGetValue(key, out var found) ? found : 0", OperandFlags.None, "found,key,map,var"),
                ("item => item.Length", OperandFlags.AnonymousFunction, "item")
            ],
            operands.Arguments.Select(argument => Describe(method, argument)));
        Assert.Equal(operands.Arguments, call.Arguments.Select(argument => argument.Operand!));
    }

    [Fact]
    public void ReadProjection_Should_RecordTheOtherNames_When_AMemberOrALocalIsNamed()
    {
        // arrange
        var projection = SyntaxFactory.ParseExpression("x.Length + items.Sum(item => item.Count) + offset");

        // act
        var operand = OperandInspector.ReadProjection(projection, 0);

        // assert
        Assert.Equal(
            ("items,offset,x", "Count,Length,Sum,item"),
            (string.Join(",", operand.Names), string.Join(",", operand.OtherNames)));
    }

    [Theory]
    [InlineData("Get<int, string>(x)", true, 1, 2, "int")]
    [InlineData("S.Get<int?>(x)", true, 1, 1, "int?")]
    [InlineData("x.Get(y, z)", true, 2, 0, null)]
    [InlineData("new Get<string>(x)", false, 1, 1, "string")]
    [InlineData("new S.Get<string>(x)", false, 1, 1, "string")]
    [InlineData("new global::Get<string>(x)", false, 1, 1, "string")]
    [InlineData("new Get(x)", false, 1, 0, null)]
    [InlineData("new Get { Value = x }", false, 0, 0, null)]
    [InlineData("Get", false, 0, 0, null)]
    public void ReadCall_Should_RecordItsShape_When_TheCallIsWritten(
        string expression,
        bool isInvocation,
        int arguments,
        int typeArguments,
        string? firstTypeArgument)
    {
        // arrange
        var call = SyntaxFactory.ParseExpression(expression);

        // act
        var operands = OperandInspector.ReadCall(call, 0);

        // assert
        Assert.Equal(
            (isInvocation, arguments, typeArguments, firstTypeArgument),
            (operands.IsInvocation, operands.Arguments.Count, operands.TypeArgumentCount, operands.FirstTypeArgument));
        Assert.Equal(call.GetFirstToken().Span.End, operands.FirstTokenEnd);
    }

    [Theory]
    [InlineData("@class")]
    [InlineData("\\u0063lass")]
    [InlineData("@class + 1")]
    [InlineData("\\u0063lass + 1")]
    public void ReadExpression_Should_RecordTheNameItMeans_When_ItIsWrittenEscaped(string expression)
    {
        // arrange
        var operand = SyntaxFactory.ParseExpression(expression);

        // act
        var info = OperandInspector.ReadExpression(operand, 0);

        // assert
        Assert.Equal("class", Assert.Single(info.Names));
    }

    [Theory]
    [InlineData("Ok<string?>(x)", 1, true)]
    [InlineData("Flow.Ok<int?>(x)", 1, true)]
    [InlineData("Flow.Ok<int>(x)", 1, false)]
    [InlineData("Flow.Ok<int?, string>(x)", 1, false)]
    [InlineData("Flow.Ok(x)", 1, false)]
    [InlineData("Flow.Ok()", 0, false)]
    public void ReadOk_Should_RecordTheArgumentAndTheNullableType_When_OkIsCalled(
        string expression,
        int arguments,
        bool isExplicitNullable)
    {
        // arrange
        var call = (InvocationExpressionSyntax)SyntaxFactory.ParseExpression(expression);

        // act
        var operands = OperandInspector.ReadOk(call, 0);

        // assert
        Assert.True(operands.IsInvocation);
        Assert.Equal((arguments, isExplicitNullable), (operands.Arguments.Count, operands.IsExplicitNullableOk));
        Assert.Empty(operands.Expression.Names);
    }

    [Theory]
    [InlineData("Flow.Ok(Offset)", "Flow.Ok(Offset)", "")]
    [InlineData("Flow.Error(new Missing())", "Flow.Error(new Missing())", "Flow,Missing")]
    [InlineData("this.Next", "this.Next", "")]
    [InlineData("Next", "Next", "Next")]
    [InlineData("new Handwritten()", "new Handwritten()", "Handwritten")]
    public void Inspect_Should_RecordTheExpression_When_TheCompositionIsOneOperation(
        string expression,
        string text,
        string names)
    {
        // arrange
        var source = $$"""
            using System.Threading.Tasks;
            using Foam;

            public sealed record Missing;

            public sealed record Handwritten : IStep<int>
            {
                public ValueTask<Result<int>> RunAsync(StepContext context) => default;
            }

            [Step]
            public partial record Caller(int Offset, IStep<int> Next)
            {
                private IStep<int> Execute() => {{expression}};
            }
            """;

        // act
        var (method, root) = InspectRoot(source);

        // assert
        var operand = root.ExpressionOperands!.Expression;
        Assert.Equal((text, names), (Text(method, operand.Span), string.Join(",", operand.Names)));
    }

    [Fact]
    public void Inspect_Should_RecordTheMethodGroup_When_ThenTakesAFactory()
    {
        // arrange
        const string source = """
            using Foam;

            [Step]
            public partial record Source
            {
                private Result<int> Execute() => Flow.Ok(1);
            }

            [Step]
            public partial record Caller
            {
                private IStep<int> Execute() => new Source().Then(Double);
            }
            """;

        // act
        var (method, chain) = Inspect(source);

        // assert
        var factory = Assert.IsType<CallOperationInfo>(chain.Children[1]);
        var operands = factory.ExpressionOperands!;
        Assert.Equal(("Double", OperandFlags.Identifier, "Double"), Describe(method, operands.Expression));
        Assert.Equal("Double", FirstToken(method, operands));
        Assert.False(operands.IsInvocation);
        Assert.Equal(operands.Expression, Assert.Single(factory.Arguments).Operand);
    }

    [Theory]
    [InlineData("from x in new Source() select x!", true)]
    [InlineData("from x in new Source() select (x!)", false)]
    [InlineData("from x in new Source() select x", false)]
    public void Inspect_Should_RecordTheSuppressedSelect_When_TheCompositionIsAQuery(string query, bool expected)
    {
        // arrange
        var source = $$"""
            using Foam;

            [Step]
            public partial record Source
            {
                private Result<string> Execute() => Flow.Ok("");
            }

            [Step]
            public partial record Caller(int Offset)
            {
                private IStep<string> Execute() => {{query}};
            }
            """;
        var branches = source.Replace(query, $"Offset switch {{ var seen => {query} }}");

        // act
        var (_, root) = InspectRoot(source);
        var (_, conditional) = InspectRoot(branches);

        // assert
        Assert.Equal(expected, root.Syntax!.HasSuppressedSelect);
        var choice = Assert.IsType<ChoiceOperationInfo>(conditional);
        Assert.Equal(PlanForm.Pattern, choice.Children[0].Syntax!.Form);
        Assert.Equal(expected, choice.Children[0].Syntax!.HasSuppressedSelect);
    }

    [Theory]
    [InlineData("var __child = 1;", "__child")]
    [InlineData("var @__child_ = 1; var __child = 2; __child++;", "__child,__child_")]
    [InlineData("var __ch\\u0069ld = 1;", "__child")]
    [InlineData("var __c\u2060hild = 1;", "__child")]
    [InlineData("var child = \"__child\";", "")]
    [InlineData("var child = 1;", "")]
    public void Read_Should_RecordTheChildNames_When_TheMethodUsesThem(string statements, string expected)
    {
        // arrange
        var source = $$"""
            public class Caller
            {
                private void Execute() { {{statements}} }
            }
            """;
        var cancellationToken = TestContext.Current.CancellationToken;
        var compilation = new CompilationTest(source).Compilation;
        var tree = Assert.Single(compilation.SyntaxTrees);
        var method = tree.GetRoot(cancellationToken).DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
        var model = compilation.GetSemanticModel(tree);
        var owner = model.GetDeclaredSymbol(method, cancellationToken)!.ContainingType;

        // act
        var authored = PlanNodeSourceInfo.Read(method, owner, model, cancellationToken);

        // assert
        Assert.Equal(expected, string.Join(",", authored.ChildNames));
    }

    [Theory]
    [InlineData("#pragma warning disable\nprivate void Execute() { }", LanguageVersion.Latest)]
    [InlineData("private int Execute() => 0b1;", LanguageVersion.CSharp6)]
    public void Read_Should_LetLoweringCopyTheMethod_When_ItsOwnTextHasNoObstacle(
        string member,
        LanguageVersion version)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var test = new CompilationTest($"public class Caller\n{{\n{member}\n}}");
        test.SetParseOptions("Steps.cs", new CSharpParseOptions(version));
        var tree = Assert.Single(test.Compilation.SyntaxTrees);
        var method = tree.GetRoot(cancellationToken).DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
        var model = test.Compilation.GetSemanticModel(tree);
        var owner = model.GetDeclaredSymbol(method, cancellationToken)!.ContainingType;

        // act
        var authored = PlanNodeSourceInfo.Read(method, owner, model, cancellationToken);

        // assert
        Assert.True(method.ContainsDirectives || method.ContainsDiagnostics);
        Assert.Null(authored.DirectiveOrErrorSpan);
    }

    [Fact]
    public void Generate_Should_CopyTheCancellationHandler_When_ItsArgumentIsDynamic()
    {
        // arrange
        const string source = """
            using System.Threading;
            using Foam;

            [Step]
            public partial record Inner
            {
                private IStep<int> Execute() => Flow.Ok(1);
            }

            [Step]
            public partial record Caller(object Reason, CancellationToken Token)
            {
                private IStep<int> Execute() => Flow.Provide(new Inner(), Token, () => Flow.Error((dynamic)Reason));
            }
            """;

        // act
        var run = new CompilationTest(source).Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal(Errors.DynamicallyBuiltStep.Id, Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.Contains("return Flow.Error((dynamic)Reason);", run.GetSource("Foam.PlanNodes.Caller.0"));
    }

    [Theory]
    [InlineData("value", "value:None")]
    [InlineData("box.Size > 0", "box:Receiver")]
    [InlineData("value is System.DayOfWeek.Monday", "value:None,System:TypeName")]
    [InlineData("value is Limit or 1", "value:None,Limit:TypeName")]
    [InlineData("point is { X: > 0 }", "point:None")]
    [InlineData("new Box { Size = size }.Size > 0", "Box:TypeName,size:None")]
    [InlineData("Check($\"{name}\")", "Check:None,name:Interpolated")]
    [InlineData("Check(new { name, Other = other })", "Check:None,name:AnonymousMember,other:None")]
    [InlineData("Check((name, other))", "Check:None,name:TupleElement,other:TupleElement")]
    [InlineData("Check((name, name: other))", "Check:None,name:None,other:None")]
    [InlineData("Check((Item1, other))", "Check:None,Item1:None,other:TupleElement")]
    [InlineData("items.Any(item => item == limit)", "items:Receiver,limit:None")]
    public void ReadConditional_Should_RecordHowTheConditionUsesNames_When_ItNamesThem(
        string condition,
        string expected)
    {
        // arrange
        var conditional = Parse<ConditionalExpressionSyntax>($"{condition} ? 1 : 2");

        // act
        var operands = OperandInspector.ReadConditional(conditional, 0);

        // assert
        Assert.Equal(expected, string.Join(",", operands.Uses.Select(use => $"{use.Name}:{use.Flags}")));
    }

    [Fact]
    public void ReadConditional_Should_RecordTheVariables_When_TheConditionDeclaresNames()
    {
        // arrange
        const string source = """
            value is string text && (from item in items select item).Any(entry => entry is var inner)
                ? Run(text => text, value => value, other => other)
                : text
            """;
        var conditional = Parse<ConditionalExpressionSyntax>(source);

        // act
        var operands = OperandInspector.ReadConditional(conditional, 0);

        // assert
        Assert.Equal(conditional.Condition.ToString(), Text(source, operands.Condition.Span));
        Assert.Equal(conditional.WhenTrue.ToString(), Text(source, operands.WhenTrue));
        Assert.Equal(conditional.WhenFalse.ToString(), Text(source, operands.WhenFalse));
        Assert.Equal(
            [("text", "text", true), ("item", "item", false)],
            operands.Variables.Select(variable =>
                (variable.Name, Text(source, variable.Identifier), variable.IsPatternVariable)
            ));
    }

    [Theory]
    [InlineData("value is string text", "value")]
    [InlineData("(value) is string text", "(value)")]
    [InlineData("value.Length is > 0", "value.Length")]
    [InlineData("value != null && value is string", null)]
    public void ReadConditional_Should_RecordTheTestedValue_When_TheConditionIsAnIsPattern(
        string condition,
        string? subject)
    {
        // arrange
        var source = $"{condition} ? 1 : 2";

        // act
        var operands = OperandInspector.ReadConditional(Parse<ConditionalExpressionSyntax>(source), 0);

        // assert
        Assert.Equal(subject, operands.PatternSubject is { } tested ? Text(source, tested.Span) : null);
    }

    [Theory]
    [InlineData("value switch { 1 => first, _ => second.Next }", false, "value", "value", null)]
    [InlineData("(value) switch { 1 => first, _ => second.Next }", true, "(value)", "(", "value")]
    [InlineData("value.Error switch { 1 => first, _ => second.Next }", true, "value.Error", "value", "value.Error")]
    public void ReadSwitch_Should_RecordTheSubjectKeywordAndResults_When_ASwitchIsWritten(
        string source,
        bool isErrorSwitch,
        string subject,
        string firstToken,
        string? unwrapped)
    {
        // arrange
        var match = Parse<SwitchExpressionSyntax>(source);

        // act
        var operands = OperandInspector.ReadSwitch(match, isErrorSwitch, 0);

        // assert
        Assert.Equal(source, Text(source, operands.Expression.Span));
        Assert.Equal("first,second,value", string.Join(",", operands.Expression.Names));
        Assert.Equal(subject, Text(source, operands.Subject.Span));
        Assert.Equal(unwrapped, operands.UnwrappedSubject);
        Assert.Equal("switch", Text(source, operands.Keyword));
        Assert.Equal(
            firstToken,
            source[operands.Subject.Span.Start..operands.SubjectFirstTokenEnd]);
        Assert.Equal(["first", "second.Next"], operands.Results.Select(result => Text(source, result)));
    }

    [Theory]
    [InlineData("string text => Flow.Ok(text.Length)", "Flow.Ok(text.Length)")]
    [InlineData("string Foam => (Foam.IStep<int>)Flow.Ok(1)", "Flow.Ok(1)")]
    // A rejected query body is no expression.
    [InlineData("string text => from a in Flow.Ok(1) select a into b select b", null)]
    public void Inspect_Should_RecordTheBody_When_APatternArmBindsAName(string arm, string? expected)
    {
        // arrange
        var source = $$"""
            using Foam;

            [Step]
            public partial record Caller(object Value)
            {
                private IStep<int> Execute() => Value switch { {{arm}}, _ => Flow.Ok(0) };
            }
            """;

        // act
        var (method, root) = InspectRoot(source);

        // assert
        var syntax = Assert.IsType<ChoiceOperationInfo>(root).Children[0].Syntax!;
        Assert.Equal(PlanForm.Pattern, syntax.Form);
        Assert.Equal(expected, syntax.BranchBody is { } body ? Text(method, body) : null);
    }

    [Fact]
    public void Inspect_Should_RecordTheHandlerAndItsMappedErrors_When_MapErrorTakesTheWholeError()
    {
        // arrange
        const string source = """
            using Foam;

            public sealed record Missing;
            public sealed record Denied;
            public sealed record Other;

            [Step]
            public partial record Source
            {
                private Result<int> Execute() => Flow.Error(new Missing());
            }

            [Step]
            public partial record Caller
            {
                private IStep<int> Execute()
                    => new Source().MapError(error => (object)(error switch
                    {
                        Missing => new Other(),
                        Denied => new Other()!,
                        _ => error
                    }));
            }
            """;

        // act
        var (method, root) = InspectRoot(source);
        var (_, recovered) = InspectRoot(source.Replace("MapError(error => (object)", "OrElse(error => "));

        // assert
        var recovery = Assert.IsType<RecoveryOperationInfo>(root);
        var handler = Assert.IsType<ChoiceOperationInfo>(recovery.Children[1]);
        var operand = recovery.HandlerOperand!;
        Assert.StartsWith("error switch", Text(method, operand.Span));
        Assert.EndsWith("}", Text(method, operand.Span));
        Assert.Equal(operand.Span, handler.SwitchOperands!.Expression.Span);
        Assert.Equal("error", handler.SwitchOperands.UnwrappedSubject);
        Assert.Equal(
            [("new Other()", OperandFlags.None), ("new Other()!", OperandFlags.SuppressedNull)],
            handler
                .Children.Take(2)
                .Select(arm =>
                    (Text(method, arm.ExpressionOperands!.Expression.Span), arm.ExpressionOperands.Expression.Flags)
                ));
        Assert.Null(Assert.IsType<RecoveryOperationInfo>(recovered).HandlerOperand);
    }

    [Theory]
    [InlineData("Value switch { string s => (")]
    [InlineData("Value switch { string s => (}")]
    public void Inspect_Should_NotThrow_When_APatternArmIsIncomplete(string body)
    {
        // arrange
        var source = $$"""
            using Foam;

            [Step]
            public partial record Caller(object Value)
            {
                private IStep<int> Execute() => {{body}};
            }
            """;

        // act
        var (_, root) = InspectRoot(source);

        // assert
        Assert.NotNull(root);
    }

    [Theory]
    [InlineData("Flow.Provide(Flow.Ok(1), Lease)", "Lease", (int)OperandFlags.Identifier, "Lease")]
    [InlineData("Flow.Provide(resource: Lease, child: Flow.Ok(1))", "Lease", (int)OperandFlags.Identifier, "Lease")]
    // C# rejects this call. The named argument still wins over the position.
    [InlineData("Flow.Provide(resource: Lease, Flow.Ok(1))", "Lease", (int)OperandFlags.Identifier, "Lease")]
    [InlineData("Flow.Provide(Flow.Ok(1), Lease, () => Flow.Error(1))", "Lease", (int)OperandFlags.Identifier, "Lease")]
    [InlineData("Flow.Provide(Flow.Ok(1), (Lease))", "(Lease)", (int)OperandFlags.Identifier, "Lease")]
    [InlineData("Flow.Provide(Flow.Ok(1), Lease!)", "Lease!", (int)OperandFlags.SuppressedNull, "Lease")]
    [InlineData("Flow.Provide(Flow.Ok(1), 42)", "42", (int)OperandFlags.Literal, "")]
    [InlineData(
        "Flow.Provide(Flow.Ok(1), null)",
        "null",
        (int)(OperandFlags.Literal | OperandFlags.NullOrDefaultLiteral),
        "")]
    [InlineData("Flow.Provide(Flow.Ok(1), (Lease, 1))", "(Lease, 1)", (int)OperandFlags.Tuple, "Lease")]
    [InlineData("Flow.Provide(Flow.Ok(1), () => Lease)", "() => Lease", (int)OperandFlags.AnonymousFunction, "Lease")]
    public void Inspect_Should_RecordTheResource_When_ProvideSuppliesOne(
        string expression,
        string resource,
        int flags,
        string names)
    {
        // arrange
        var source = $$"""
            using Foam;

            [Step]
            public partial record Caller(string Lease)
            {
                private IStep<int> Execute() => {{expression}};
            }
            """;

        // act
        var (method, root) = InspectRoot(source);

        // assert
        var provide = Assert.IsType<ProvideOperationInfo>(root);
        Assert.Equal((resource, (OperandFlags)flags, names), Describe(method, provide.ResourceOperand!));
    }

    [Theory]
    [InlineData("Lease is var held ? held : \"\"", "held:True")]
    [InlineData("(string held) => held", "held:True")]
    // Only a lambda that is the whole operand takes names from the helper's parameters.
    [InlineData("((string held) => held)", "")]
    [InlineData("() => { var held = Lease; return held; }", "held:True")]
    public void Inspect_Should_RecordTheDeclarations_When_TheResourceDeclaresNames(string resource, string expected)
    {
        // arrange
        var source = $$"""
            using Foam;

            [Step]
            public partial record Caller(string Lease)
            {
                private IStep<int> Execute() => Flow.Provide(Flow.Ok(1), {{resource}});
            }
            """;

        // act
        var (_, root) = InspectRoot(source);

        // assert
        var operand = Assert.IsType<ProvideOperationInfo>(root).ResourceOperand!;
        Assert.Equal(
            expected,
            string.Join(",", operand.Declarations.Select(item => $"{item.Name}:{item.ConflictsWithParameter}")));
    }

    [Theory]
    [InlineData("When(Enabled, Flow.Ok())", "Enabled", (int)OperandFlags.Identifier, "Enabled", "", "")]
    [InlineData("When(action: Flow.Ok(), condition: !Enabled)", "!Enabled", (int)OperandFlags.None, "Enabled", "", "")]
    [InlineData("When((Enabled!), Flow.Ok())", "(Enabled!)", (int)OperandFlags.SuppressedNull, "Enabled", "", "")]
    [InlineData("When(true, Flow.Ok())", "true", (int)OperandFlags.Literal, "", "", "")]
    [InlineData(
        "When(Text.Length is var size && size > 0, Flow.Ok())",
        "Text.Length is var size && size > 0",
        (int)OperandFlags.None,
        "Text,size",
        "Length",
        "size")]
    public void Inspect_Should_RecordTheCondition_When_AStepRunsOnOne(
        string call,
        string condition,
        int flags,
        string names,
        string otherNames,
        string declared)
    {
        // arrange
        var source = $$"""
            using Foam;

            [Step]
            public partial record Caller(bool Enabled, string Text)
            {
                private IStep<Unit> Execute() => Flow.{{call}};
            }
            """;

        // act
        var (method, root) = InspectRoot(source);

        // assert
        var operand = Assert.IsType<WhenOperationInfo>(root).ConditionOperand!;
        Assert.Equal((condition, (OperandFlags)flags, names), Describe(method, operand));
        Assert.Equal(otherNames, string.Join(",", operand.OtherNames));
        Assert.Equal(declared, string.Join(",", operand.Declarations.Select(item => item.Name)));
    }

    [Theory]
    [InlineData("Flow.Provide(Flow.Ok(1), )")]
    [InlineData("Flow.Provide(Flow.Ok(1), (")]
    [InlineData("Flow.When((")]
    [InlineData("Flow.When(")]
    public void Inspect_Should_NotThrow_When_AResourceOrConditionIsIncomplete(string expression)
    {
        // arrange
        var source = $$"""
            using Foam;

            [Step]
            public partial record Caller
            {
                private IStep<Unit> Execute() => {{expression}};
            }
            """;

        // act
        var (_, root) = InspectRoot(source);

        // assert
        Assert.NotNull(root);
    }

    [Theory]
    [InlineData("Flow.ForEach(Items!, item => new Source())", "Items!", (int)OperandFlags.SuppressedNull, null)]
    [InlineData("Flow.ForEach(body: item => new Source(), source: Items)", "Items", (int)OperandFlags.Identifier, null)]
    [InlineData("Flow.ParallelForEach(Items, item => new Source())", "Items", (int)OperandFlags.Identifier, null)]
    [InlineData(
        "Flow.ParallelForEach(Items, item => new Source(), Limit * 2)",
        "Items",
        (int)OperandFlags.Identifier,
        "Limit * 2")]
    [InlineData(
        "Flow.ParallelForEach(maxDegreeOfParallelism: Limit, body: item => new Source(), source: Items)",
        "Items",
        (int)OperandFlags.Identifier,
        "Limit")]
    public void Inspect_Should_RecordTheSourceAndTheLimit_When_ALoopHasThem(
        string expression,
        string items,
        int flags,
        string? limit)
    {
        // arrange
        var source = $$"""
            using System.Collections.Generic;
            using Foam;

            [Step]
            public partial record Source
            {
                private Result<int> Execute() => Flow.Ok(1);
            }

            [Step]
            public partial record Caller(IReadOnlyList<string> Items, int Limit)
            {
                private IStep<Unit> Execute() => {{expression}};
            }
            """;

        // act
        var (method, root) = InspectRoot(source);

        // assert
        var loop = Assert.IsType<ForEachOperationInfo>(root);
        Assert.Equal((items, (OperandFlags)flags), (Text(method, loop.SourceOperand.Span), loop.SourceOperand.Flags));
        Assert.Equal("Items", Assert.Single(loop.SourceOperand.Names));
        Assert.Equal(limit, loop.LimitOperand is { } operand ? Text(method, operand.Span) : null);
    }

    [Theory]
    [InlineData("Flow.ForEach(, item => Flow.Ok())")]
    [InlineData("Flow.ForEach(Items, item => )")]
    [InlineData("Flow.ParallelForEach(Items, item => Flow.Ok(), )")]
    [InlineData("Flow.ParallelForEach(Items, item => Flow.Ok(), (")]
    public void Inspect_Should_NotThrow_When_ALoopIsIncomplete(string expression)
    {
        // arrange
        var source = $$"""
            using System.Collections.Generic;
            using Foam;

            [Step]
            public partial record Caller(IReadOnlyList<string> Items)
            {
                private IStep<Unit> Execute() => {{expression}};
            }
            """;

        // act
        var (_, root) = InspectRoot(source);

        // assert
        Assert.NotNull(root);
    }

    [Fact]
    public void Generate_Should_QualifyTheNarrowedMember_When_ALambdaResourceTakesItsName()
    {
        // arrange
        const string source = """
            #nullable enable
            using System;
            using Foam;

            [Step]
            public partial record Inner
            {
                private IStep<int> Execute() => Flow.Ok(1);
            }

            [Step]
            public partial record Caller(string? Text)
            {
                private IStep<int> Execute()
                    => Text != null
                        ? Flow.Provide<int, Func<string, int>>(new Inner(), (string Text) => Text.Length)
                        : new Inner();
            }
            """;

        // act
        var run = new CompilationTest(source).Run();

        // assert
        Assert.Contains("__FoamAssume(this.Text != null);", run.GetSource("Foam.PlanNodes.Caller.0"));
    }

    [Theory]
    [InlineData("x", "y")]
    [InlineData("@x", "@class")]
    [InlineData(@"\u0078", @"@\u0079")]
    public void Inspect_Should_RecordTheRangeVariablesAsWritten_When_AQueryNamesThem(string range, string let)
    {
        // act
        var (_, clauses) = InspectQuery($"from {range} in Flow.Ok(1) from z in Flow.Ok(2) let {let} = 3 select z");

        // assert
        Assert.Equal([range, "z", let, null], clauses.Select(static clause => clause.Syntax?.RangeVariable));
    }

    [Theory]
    [InlineData("x", null)]
    [InlineData("int x", (int)PlanForm.Typed)]
    public void Inspect_Should_RecordTheExplicitType_When_AFromClauseHasOne(string variable, int? form)
    {
        // act
        var (_, clauses) = InspectQuery($"from {variable} in Flow.Ok(1) from {variable}2 in Flow.Ok(2) select 3");

        // assert
        Assert.Equal([(PlanForm?)form, (PlanForm?)form], clauses.Take(2).Select(static clause => clause.Syntax!.Form));
    }

    [Theory]
    [InlineData("x", "x", (int)OperandFlags.Identifier, "x", "", "")]
    [InlineData("(x)", "(x)", (int)OperandFlags.Identifier, "x", "", "")]
    [InlineData("x!", "x!", (int)OperandFlags.SuppressedNull, "x", "", "")]
    [InlineData("(x!)", "(x!)", (int)OperandFlags.SuppressedNull, "x", "", "")]
    [InlineData("1", "1", (int)OperandFlags.Literal, "", "", "")]
    [InlineData("null", "null", (int)(OperandFlags.Literal | OperandFlags.NullOrDefaultLiteral), "", "", "")]
    [InlineData("(x, Offset)", "(x, Offset)", (int)OperandFlags.Tuple, "Offset,x", "", "")]
    [InlineData("x.Length + Offset", "x.Length + Offset", (int)OperandFlags.None, "Offset,x", "Length", "")]
    // Only a name the value takes from outside is read.
    [InlineData("x is var held ? held : x", "x is var held ? held : x", (int)OperandFlags.None, "x", "held", "held")]
    [InlineData("x++ + (Offset = 1)", "x++ + (Offset = 1)", (int)OperandFlags.None, "Offset,x", "", "")]
    public void Inspect_Should_RecordTheValue_When_ALetOrSelectClauseHasOne(
        string expression,
        string text,
        int flags,
        string names,
        string otherNames,
        string declared)
    {
        // act
        var (method, clauses) = InspectQuery($"from x in Flow.Ok(1) let y = {expression} select {expression}");

        // assert
        Assert.All(
            clauses.Skip(1).Cast<ProjectionOperationInfo>(),
            clause =>
            {
                var value = clause.ValueOperand!;
                Assert.Equal((text, (OperandFlags)flags, names), Describe(method, value));
                Assert.Equal(otherNames, string.Join(",", value.OtherNames));
                Assert.Equal(declared, string.Join(",", value.Declarations.Select(static item => item.Name)));
            });
    }

    [Theory]
    [InlineData("let y = x select y", true)]
    [InlineData("let @y = x select y", true)]
    [InlineData("let y = x select @y", true)]
    [InlineData("let y = x select (y)", false)]
    [InlineData("let y = x select y!", false)]
    [InlineData("let y = x select x", false)]
    [InlineData("let y = x let z = y select y", false)]
    [InlineData("let y = x where y > 0 select y", false)]
    [InlineData("from y in Flow.Ok(2) select y", false)]
    [InlineData("select x", false)]
    public void Inspect_Should_RecordWhetherTheSelectReturnsTheLastLet_When_AQueryEnds(string clauses, bool expected)
    {
        // act
        var (_, inspected) = InspectQuery("from x in Flow.Ok(1) " + clauses);

        // assert
        Assert.Equal(expected, inspected[inspected.Count - 1].Syntax?.Form == PlanForm.SelectsLastLet);
    }

    // Lowering relies on this: it does not test the shape of a query again.
    [Theory]
    [InlineData("from x in Flow.Ok(1) select x into y select y")]
    [InlineData("from x in Flow.Ok(1) group x by x")]
    public void Inspect_Should_RejectTheQuery_When_ItDoesNotEndInItsOnlySelect(string query)
    {
        // arrange
        var source = QueryStep(query);

        // act
        var (_, root) = InspectRoot(source);

        // assert
        Assert.IsType<UnknownOperationInfo>(root);
    }

    [Theory]
    [InlineData("from x in Flow.Ok(1) let y = select y")]
    [InlineData("from x in Flow.Ok(1) let = 1 select x")]
    [InlineData("from x in Flow.Ok(1) select ")]
    [InlineData("from x in Flow.Ok(1) let y = (")]
    public void Inspect_Should_NotThrow_When_AQueryIsIncomplete(string query)
    {
        // arrange
        var source = QueryStep(query);

        // act
        var (_, root) = InspectRoot(source);

        // assert
        Assert.NotNull(root);
    }

    [Fact]
    public void Generate_Should_KeepTheWrittenNames_When_AQueryEscapesThem()
    {
        // arrange
        const string source = """
            #nullable enable
            using Foam;

            [Step]
            public partial record Source
            {
                private Result<int> Execute() => Flow.Ok(1);
            }

            [Step]
            public partial record Caller
            {
                private IStep<int> Execute()
                    => from @class in new Source()
                       from @other in new Source()
                       let @sum = @class + @other
                       select sum;
            }
            """;

        // act
        var run = new CompilationTest(source).Run();

        // assert
        var plan = run.GetSource("Foam.PlanNodes.Caller.0");
        Assert.Contains("Execute_Let_sum(global::System.Int32 @class, global::System.Int32 @other)", plan);
    }

    private static string QueryStep(string query)
        => $$"""
            using Foam;

            [Step]
            public partial record Caller(int Offset)
            {
                private IStep<int> Execute() => {{query}};
            }
            """;

    // Returns the text of the composition method and the clauses of its query.
    private static (string Method, IReadOnlyList<PlanOperationInfo> Clauses) InspectQuery(string query)
    {
        var (method, root) = InspectRoot(QueryStep(query));
        return (method, [.. Assert.IsType<SequenceOperationInfo>(root).Children]);
    }

    private static T Parse<T>(string expression)
        where T : ExpressionSyntax
        => Assert.IsType<T>(SyntaxFactory.ParseExpression(expression));

    private static ContinuationOperationInfo Source(ContinuationOperationInfo continuation)
        => Assert.IsType<ContinuationOperationInfo>(continuation.Children[0]);

    private static (string Text, OperandFlags Flags, string Names) Describe(string method, OperandInfo operand)
        => (Text(method, operand.Span), operand.Flags, string.Join(",", operand.Names));

    private static string Text(string method, Microsoft.CodeAnalysis.Text.TextSpan span)
        => method.Substring(span.Start, span.Length);

    private static string FirstToken(string method, ExpressionOperandsInfo operands)
        => method[operands.Expression.Span.Start..operands.FirstTokenEnd];

    // Returns the text of the composition method and the last call of its chain.
    private static (string Method, ContinuationOperationInfo Chain) Inspect(string source)
    {
        var (method, root) = InspectRoot(source);
        return (method, Assert.IsType<ContinuationOperationInfo>(root));
    }

    // The inspector also runs on code that is half typed.
    [Theory]
    [InlineData("error => ()")]
    [InlineData("error => (object)")]
    [InlineData("error => (object)()")]
    [InlineData("error => (error switch )")]
    [InlineData("error => ")]
    [InlineData("error => (;")]
    [InlineData("error => (}")]
    public void Inspect_Should_NotThrow_When_TheMapErrorBodyIsIncomplete(string handler)
    {
        // arrange
        var source = $$"""
            using Foam;

            [Step]
            public partial record Source
            {
                private Result<int> Execute() => Flow.Ok(1);
            }

            [Step]
            public partial record Caller
            {
                private IStep<int> Execute() => new Source().MapError({{handler}});
            }
            """;

        // act
        var (_, root) = InspectRoot(source);

        // assert
        Assert.NotNull(root);
    }

    [Theory]
    [InlineData("new Project(1)", false)]
    [InlineData("1", false)]
    [InlineData("(Project)new Project(1)", false)]
    [InlineData("new Load(1)", true)]
    [InlineData("new Derived(1)", true)]
    public void Inspect_Should_RequestFactoryDeclarations_When_AnOkOperandCanBecomeRunnable(
        string operand,
        bool expected)
    {
        // arrange
        var source = $$"""
            using Foam;
            using static Foam.Flow;

            public sealed record Project(int Id);
            [Step] public partial record Load(int Id) { private int Execute() => Id; }
            public sealed record Derived(int Id) : Load(Id);

            [Step] public partial record Caller
            {
                private IStep<int> Execute() => Ok({{operand}}).Map(_ => 1);
            }
            """;

        // act
        InspectRoot(source, out var needsDeclarations);

        // assert
        Assert.Equal(expected, needsDeclarations);
    }

    [Theory]
    [InlineData("Tagged(Load(Id), \"x\")", false)]
    [InlineData("Labeled(next: Load(Id), label: \"a\", number: 4)", false)]
    [InlineData("Tagged(Load(Id), Tag)", false)]
    [InlineData("Labeled(Load(Id), Flow.Ok(1), 4)", true)]
    [InlineData("Labeled(Load(Id), Load(Id), 4)", true)]
    [InlineData("Labeled(Load(Id), new S.Load(Id), 4)", true)]
    public void Inspect_Should_RequestFactoryDeclarations_When_AWrapperMayCaptureAnEarlierStep(
        string expression,
        bool expected)
    {
        // arrange
        var source = $$"""
            using Foam;
            using static SExtensions;

            public static partial class S
            {
                [Step] public partial record Load(int Id) { private int Execute() => Id; }
                [Step] public partial record Tagged<T>(IStep<T> Next, string Tag)
                {
                    private IStep<T> Execute() => Next;
                }
                [Step] public partial record Labeled<T>(object Label, IStep<T> Next, int Number)
                {
                    private IStep<T> Execute() => Next;
                }
            }
            [Step] public partial record Caller(int Id, string Tag)
            {
                private IStep<int> Execute() => {{expression}};
            }
            """;

        // act
        InspectRoot(source, out var needsDeclarations);

        // assert
        Assert.Equal(expected, needsDeclarations);
    }

    // Returns the text of the composition method and its outermost operation.
    private static (string Method, PlanOperationInfo Root) InspectRoot(string source) => InspectRoot(source, out _);

    private static (string Method, PlanOperationInfo Root) InspectRoot(string source, out bool needsDeclarations)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var compilation = new CompilationTest(source).Compilation;
        var tree = Assert.Single(compilation.SyntaxTrees);
        var declaration = tree.GetRoot(cancellationToken)
            .DescendantNodes()
            .OfType<RecordDeclarationSyntax>()
            .Single(static type => type.Identifier.ValueText == "Caller");
        var method = declaration.Members.OfType<MethodDeclarationSyntax>().Single();
        var model = compilation.GetSemanticModel(tree);
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        var context = new InspectionContext(
            declaration,
            model.GetDeclaredSymbol(declaration, cancellationToken)!,
            model,
            symbols,
            cancellationToken);
        var overloads = new OverloadBinder(compilation, declarations: null);
        var inspector = new PlanInspector(
            context,
            new FactoryUsingResolver(compilation, default, cancellationToken),
            overloads);

        Assert.True(inspector.TryHandle(symbols, method, model, cancellationToken, out var info));
        needsDeclarations = overloads.NeedsDeclarations;

        var body = Assert.IsType<PlanBodyInfo>(info);
        return (method.ToString(), body.Root);
    }
}
