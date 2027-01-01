namespace Foam.Analyzers.Tests;

public sealed class RequiredNullResultTests
{
    private const string LoadRole = "Items.LoadRole().Do(x => ";
    private const string LoadKind = "Items.LoadValue<RoleKind?>(Example.RoleKind.Reader)";
    private const string Discard = ").Map(_ => (Item?)null)";

    [Theory]
    [InlineData("from x in Items.Load() where x is null ? Ok() : Items.Check(x) select x")]
    [InlineData("from x in Items.Load() where x is not null ? Items.Check(x) : Ok() select x")]
    [InlineData("from x in Items.Load() where x is { } ? Items.Check(x) : Ok() select x")]
    [InlineData("from x in Items.Load() where x is { } item ? Items.Check(item) : Ok() select x")]
    [InlineData("from x in Items.Load() where x == null ? Ok() : Items.Check(x) select x")]
    [InlineData("from x in Items.Load() where null != x ? Items.Check(x) : Ok() select x")]
    [InlineData("from x in Items.Load() where x switch { null => Ok(), _ => Items.Check(x) } select x")]
    [InlineData("from x in Items.Load() where x is null && Flag ? Ok() : x is null ? Ok() : Items.Check(x) select x")]
    [InlineData("from x in Items.Load() where !(x is not (null)) ? Ok() : Items.Check(x) select x")]
    [InlineData("from x in Items.Load() let alias = x where alias is null ? Ok() : Items.Check(alias) select x")]
    [InlineData("Items.Load().Then(x => x is null ? Ok<Item?>(null)" + " : Ok(from r in Items.Check(x) select x))")]
    [InlineData(
        "from x in Items.Load() where x is null || !IsValid(x) ? Error(new Missing())"
            + " : Ok(Items.Check(x)) select x")]
    [InlineData("from x in Items.Load() where x is not null || Flag ? Items.Check(x) : Ok() select x")]
    [InlineData("from x in Operators.OrNull(Items.Find(1)) where x is null ? Ok() : Items.Check(x) select x")]
    [InlineData("from x in Operators.OrNull(Items.Find(1)) where x == null ? Ok() : Items.Check(x) select x")]
    [InlineData("Items.Load().Then(x => x == null ? Ok<Item?>(null) : Error(new Denied()))")]
    [InlineData(
        "from x in Items.LoadValue<Custom?>(new Custom())"
            + " where null == x ? Ok() : Items.CheckObject(x) select (Item?)null")]
    [InlineData(
        "from x in Items.LoadValue<Custom?>(new Custom())"
            + " where x == null ? Ok() : Items.CheckObject(x) select (Item?)null")]
    [InlineData(
        "from x in Items.LoadValue<Base?>(new Derived())"
            + " where x == null ? Ok() : Items.CheckObject(x) select (Item?)null")]
    [InlineData(
        "from x in Items.LoadValue<Child?>(new Child())"
            + " where x == null ? Ok() : Items.CheckObject(x) select (Item?)null")]
    [InlineData(
        "from x in Items.LoadValue<Plain?>(new Plain())"
            + " where x != null ? Items.CheckObject(x) : Ok() select (Item?)null")]
    [InlineData(
        "from x in (Flag ? Ok(Items.Load()) : Ok<Item?>(null))" + " where x is null ? Ok() : Items.Check(x) select x")]
    [InlineData(
        "from original in Items.Load() from x in (Flag ? Ok(original) : Ok(original))"
            + " where x is null ? Ok() : Items.Check(original) select x")]
    [InlineData("from x in Items.LoadObject() where null == x ? Ok() : Items.CheckObject(x) select (Item?)x")]
    [InlineData("from x in Items.LoadNumber() where x == null ? Ok() : Items.CheckNumber(x) select (Item?)null")]
    [InlineData(
        "from x in Items.Load() where x is var alias ? (alias is null ? Ok() : Items.Check(alias))"
            + " : Items.Check(x) select x")]
    public async Task Analyze_Should_AcceptPlan_When_OnlyTheNullPathSkipsTheCheck(string body)
    {
        // arrange
        var test = Create(body);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(diagnostics);
        run.AssertValid();
    }

    [Theory]
    [InlineData("from x in Items.Load() where x is null ? Items.Check(x) : Ok() select x", "Items.Load()")]
    [InlineData("from x in Items.Load() where x is null ? Ok() : Ok() select x", "Items.Load()")]
    [InlineData("from x in Items.Load() where x is null || Flag ? Ok() : Items.Check(x) select x", "Items.Load()")]
    [InlineData(
        "from x in Items.Load() let other = Other where other is null ? Ok() : Items.Check(x) select x",
        "Items.Load()")]
    [InlineData("from x in Items.Load() where IsNull(x) ? Ok() : Items.Check(x) select x", "Items.Load()")]
    [InlineData("from x in Items.Load() where x!.Other is null ? Ok() : Items.Check(x) select x", "Items.Load()")]
    [InlineData(
        "from x in Items.LoadNumber() where x.HasValue ? Items.CheckNumber(x) : Ok() select (Item?)null",
        "Items.LoadNumber()")]
    [InlineData(
        "from x in Items.LoadSpecial() where x == null ? Ok() : Items.CheckSpecial(x) select (Item?)null",
        "Items.LoadSpecial()")]
    [InlineData(
        "from x in Items.LoadValue<dynamic>(new Item())"
            + " where x is null ? Ok() : Items.CheckObject((object?)x) select (Item?)null",
        "Items.LoadValue<dynamic>(new Item())")]
    [InlineData(
        "from x in Items.LoadValue<dynamic>(new Item())"
            + " where x == null ? Ok() : Items.CheckObject((object?)x) select (Item?)null",
        "Items.LoadValue<dynamic>(new Item())")]
    [InlineData(
        "from x in Items.Load() where x is null && new ChoiceFlag() ? Ok() : Items.Check(x) select x",
        "Items.Load()")]
    [InlineData("from x in Items.Load() where x switch { null when Flag => Ok(), _ => Ok() } select x", "Items.Load()")]
    [InlineData(
        "from original in Items.Load() from x in (Flag ? Ok(original) : Ok<Item?>(null))"
            + " where x is null ? Ok() : Items.Check(x) select x",
        "Items.Load()")]
    [InlineData(
        "from original in Items.Load() from x in (Flag ? Ok(original) : Ok<Item?>(null))"
            + " where x is null ? Ok() : Items.Check(original) select x",
        "Items.Load()")]
    [InlineData("Items.Load().IfNull(() => Error(new Missing()))", "Items.Load()")]
    [InlineData(
        "from original in Items.Load()"
            + " from x in Operators.OrNull(Items.Check(original).Map(_ => original))"
            + " where x is null ? Ok() : Items.Check(x) select x",
        "Items.Load()")]
    [InlineData(
        "from x in Operators.OrNull(Items.Find(1)) where x is null ? Items.Check(x) : Ok() select x",
        "Items.Find(1)")]
    public async Task Analyze_Should_ReportUncheckedResult_When_APathCanSkipTheCheckWithAValue(string body, string call)
    {
        // arrange
        var test = Create(body);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var error = Assert.Single(diagnostics);
        Assert.Equal("FOAM411", error.Id);
        var text = run.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken);
        Assert.Equal(call, text.ToString(error.Location.SourceSpan));
    }

    [Theory]
    [InlineData(
        "Items.Load().Do(x => When(x is not null, Items.Check(x)))",
        "Items.Load().Do(x => When(x is null, Items.Check(x)))")]
    [InlineData(
        "Items.Load().Do(x => When(x != null, Items.Check(x)))",
        "Items.Load().Do(x => When(x == null, Items.Check(x)))")]
    [InlineData(
        "Items.Load().Do(x => When(x is { }, Items.Check(x)))",
        "Items.Load().Do(x => When(x is not { }, Items.Check(x)))")]
    [InlineData(
        "Items.LoadSpecial().Do(x => When(x is not null, Items.CheckSpecial(x))).Map(_ => (Item?)null)",
        "Items.LoadSpecial().Do(x => When(x != null, Items.CheckSpecial(x))).Map(_ => (Item?)null)",
        "Items.LoadSpecial()")]
    [InlineData(
        "Items.Load().Do(x => When(x is not null || Flag, Items.Check(x)))",
        "Items.Load().Do(x => When(x is not null && Flag, Items.Check(x)))")]
    [InlineData(
        "Items.Load().Do(x => When(!(x is null && Flag), Items.Check(x)))",
        "Items.Load().Do(x => When(!(x is null || Flag), Items.Check(x)))")]
    [InlineData(
        "Items.Load().Do(x => When(x is not null || Flag, When(x is not null, Items.Check(x))))",
        "Items.Load().Do(x => When(x is not null || Flag, When(Flag, Items.Check(x))))")]
    [InlineData(
        "Items.Load().Do(x => When(x is null, When(Flag, Ok())).Then(_ => When(x is not null, Items.Check(x))))",
        "Items.Load().Do(x => When(x is null, When(Flag, Ok())).Then(_ => When(Flag, Items.Check(x))))")]
    [InlineData(
        "from x in Items.Load() let other = Other where When(x is not null, Items.Check(x)) select x",
        "from x in Items.Load() let other = Other where When(other is not null, Items.Check(x)) select x")]
    [InlineData(
        "Items.Load().Do(x => x switch { { } => Ok(Items.Check(x)), _ => Ok() })",
        "Items.Load().Do(x => x switch { { Other: not null } => Ok(Items.Check(x)), _ => Ok() })")]
    [InlineData(
        "Items.Load().Do(x => x switch { { } y => Ok(Items.Check(y)), var rest => Ok() })",
        "Items.Load().Do(x => x switch { { } y when Flag => Ok(Items.Check(y)), _ => Ok() })")]
    [InlineData(
        "Items.Load().Do(x => x switch { not null => Ok(Items.Check(x)), _ => Ok() })",
        "Items.Load().Do(x => x switch { not null when Flag => Ok(Items.Check(x)), _ => Ok() })")]
    [InlineData(
        "Items.LoadObject().Do(x => x switch { object y => Ok(Items.CheckObject(y)), _ => Ok() })"
            + ".Map(_ => (Item?)null)",
        "Items.LoadObject().Do(x => x switch { Item y => Ok(Items.Check(y)), _ => Ok() })" + ".Map(_ => (Item?)null)",
        "Items.LoadObject()")]
    [InlineData(
        "Items.Load().Do(x => x switch { Item => Ok(Items.Check(x)), var rest => Ok() })",
        "Items.Load().Do(x => x switch { Item when Flag => Ok(Items.Check(x)), var rest => Ok() })")]
    [InlineData(
        "Items.Load().Do(x => x is not { } ? Ok() : Ok(Items.Check(x)))",
        "Items.Load().Do(x => x is not { Other: not null } ? Ok() : Ok(Items.Check(x)))")]
    [InlineData(
        "Items.Load().Do(x => x is not { } y ? Ok() : Ok(Items.Check(y)))",
        "Items.Load().Do(x => x is not { Other: not null } y ? Ok() : Ok(Items.Check(y)))")]
    [InlineData(
        "Items.LoadObject().Do(x => x is object y ? Ok(Items.CheckObject(y)) : Ok()).Map(_ => (Item?)null)",
        "Items.LoadObject().Do(x => x is Special y ? Ok(Items.CheckSpecial(y)) : Ok()).Map(_ => (Item?)null)",
        "Items.LoadObject()")]
    [InlineData(
        "Items.LoadObject().Do(x => x is object ? Ok(Items.CheckObject(x)) : Ok()).Map(_ => (Item?)null)",
        "Items.LoadObject().Do(x => x is Item ? Ok(Items.CheckObject(x)) : Ok()).Map(_ => (Item?)null)",
        "Items.LoadObject()")]
    [InlineData(
        "Items.LoadValue<Derived?>(new Derived()).Do(x => x is Base y ? Ok(Items.CheckObject(y)) : Ok())"
            + ".Map(_ => (Item?)null)",
        "Items.LoadValue<Derived?>(new Derived()).Do(x => x is Base y && Flag ? Ok(Items.CheckObject(y)) : Ok())"
            + ".Map(_ => (Item?)null)",
        "Items.LoadValue<Derived?>(new Derived())")]
    [InlineData(
        "Items.Load().Do(x => x is IItem y ? Ok(Items.CheckObject(y)) : Ok())",
        "Items.Load().Do(x => x is IItem y && Flag ? Ok(Items.CheckObject(y)) : Ok())")]
    [InlineData(
        "Items.LoadNumber().Do(x => x is int ? Ok(Items.CheckNumber(x)) : Ok()).Map(_ => (Item?)null)",
        "Items.LoadNumber().Do(x => x is > 0 ? Ok(Items.CheckNumber(x)) : Ok()).Map(_ => (Item?)null)",
        "Items.LoadNumber()")]
    [InlineData(
        "Items.LoadNumber().Do(x => x switch { int => Ok(Items.CheckNumber(x)), _ => Ok() }).Map(_ => (Item?)null)",
        "Items.LoadNumber().Do(x => x switch { 1 => Ok(Items.CheckNumber(x)), _ => Ok() }).Map(_ => (Item?)null)",
        "Items.LoadNumber()")]
    [InlineData(
        "Items.LoadValue<Mark?>(new Mark(1)).Do(x => x is Mark ? Ok(Items.CheckMark(x)) : Ok())"
            + ".Map(_ => (Item?)null)",
        "Items.LoadValue<Mark?>(new Mark(1)).Do(x => x is Mark { Id: 1 } ? Ok(Items.CheckMark(x)) : Ok())"
            + ".Map(_ => (Item?)null)",
        "Items.LoadValue<Mark?>(new Mark(1))")]
    [InlineData(
        LoadRole + "x is string ? Ok(Items.CheckObject(x)) : Ok()" + Discard,
        LoadRole + "x is Roles.Admin ? Ok(Items.CheckObject(x)) : Ok()" + Discard,
        "Items.LoadRole()")]
    [InlineData(
        LoadRole + "When(x is string, Items.CheckObject(x))" + Discard,
        LoadRole + "When(x is Roles.Admin, Items.CheckObject(x))" + Discard,
        "Items.LoadRole()")]
    [InlineData(
        LoadRole + "x switch { string => Ok(Items.CheckObject(x)), _ => Ok() }" + Discard,
        LoadRole + "x switch { Roles.Admin => Ok(Items.CheckObject(x)), _ => Ok() }" + Discard,
        "Items.LoadRole()")]
    [InlineData(
        LoadRole + "x is RoleText ? Ok(Items.CheckObject(x)) : Ok()" + Discard,
        LoadRole + "x is Admin ? Ok(Items.CheckObject(x)) : Ok()" + Discard,
        "Items.LoadRole()")]
    [InlineData(
        LoadRole + "x is not string ? Ok() : Ok(Items.CheckObject(x))" + Discard,
        LoadRole + "x is not Roles.Admin ? Ok() : Ok(Items.CheckObject(x))" + Discard,
        "Items.LoadRole()")]
    [InlineData(
        LoadRole + "x is string ? Ok(Items.CheckObject(x)) : Ok()" + Discard,
        LoadRole + "x is Roles.Absent ? Ok(Items.CheckObject(x)) : Ok()" + Discard,
        "Items.LoadRole()")]
    [InlineData(
        "Items.LoadNumber().Do(x => x is int ? Ok(Items.CheckNumber(x)) : Ok()" + Discard,
        "Items.LoadNumber().Do(x => x is Roles.First ? Ok(Items.CheckNumber(x)) : Ok()" + Discard,
        "Items.LoadNumber()")]
    [InlineData(
        LoadKind + ".Do(x => x is Example.RoleKind ? Ok(Items.CheckKind(x)) : Ok()" + Discard,
        LoadKind + ".Do(x => x is Example.RoleKind.Admin ? Ok(Items.CheckKind(x)) : Ok()" + Discard,
        LoadKind)]
    [InlineData(
        LoadKind + ".Do(x => x is not RoleKindType ? Ok() : Ok(Items.CheckKind(x))" + Discard,
        LoadKind + ".Do(x => x is not RoleKind ? Ok() : Ok(Items.CheckKind(x))" + Discard,
        LoadKind)]
    public async Task Analyze_Should_RequireACheckOnly_When_TheUncheckedBranchMayHaveAValue(
        string accepted,
        string rejected,
        string call = "Items.Load()")
    {
        // arrange
        var acceptedTest = Create(accepted);
        var rejectedTest = Create(rejected);

        // act
        var rejectedRun = rejectedTest.Run();
        var rejectedDiagnostics = await rejectedRun.AnalyzeAsync();
        var acceptedRun = acceptedTest.Run();
        var acceptedDiagnostics = await acceptedRun.AnalyzeAsync();

        // assert
        var error = Assert.Single(rejectedDiagnostics);
        Assert.Equal("FOAM411", error.Id);
        var text = rejectedRun.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken);
        Assert.Equal(call, text.ToString(error.Location.SourceSpan));
        Assert.Empty(acceptedDiagnostics);
        acceptedRun.AssertValid();
    }

    [Theory]
    [InlineData("from x in Items.Load() where x is null ? Items.Use(x) : Items.Check(x) select x")]
    [InlineData(
        "from x in Ok(Other) from r in x is not { } y ? Ok<Item?>(null)"
            + " : Ok(Items.Check(y).Then(_ => Items.Use(x))) select r")]
    public async Task Analyze_Should_ReportInputRequirement_When_NullAnalysisDoesNotProveTheInput(string body)
    {
        // arrange
        var test = Create(body);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM401", Assert.Single(diagnostics).Id);
    }

    [Theory]
    [InlineData("object", false)]
    [InlineData("Item", true)]
    public async Task Analyze_Should_KeepGenericResultCheck_When_TypeTestMayRejectANonNullValue(
        string type,
        bool needsCheck)
    {
        // arrange
        var test = Create(
            "Ok<Item?>(null)",
            $$"""
            [Step]
            public sealed partial record TestPattern<T>(IStep<T> Next)
            {
                private IStep<T> Execute()
                    => from input in Next
                       from value in Items.LoadValue<T>(input)
                       where value is {{type}} ? Error(new Denied()) : Ok()
                       select value;
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        if (needsCheck)
        {
            Assert.Equal("FOAM411", Assert.Single(diagnostics).Id);
        }
        else
        {
            Assert.Empty(diagnostics);
            run.AssertValid();
        }
    }

    private static CompilationTest Create(string body, string additionalSteps = "")
        => new(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Example.Roles;
            using RoleKindType = Example.RoleKind;
            using RoleText = System.String;

            namespace Example;

            public static class Roles
            {
                public const string Admin = "admin";
                public const string? Absent = null;
                public const int First = 1;
            }

            public enum RoleKind { Admin, Reader }

            public interface IItem { }
            public readonly record struct Mark(int Id);

            public sealed record Item : IItem
            {
                public Item? Other { get; init; }
            }
            public sealed record Missing;
            public sealed record Denied;
            public sealed class Authorized;

            public sealed class Special
            {
                public static bool operator ==(Special? left, Special? right) => true;
                public static bool operator !=(Special? left, Special? right) => false;
                public override bool Equals(object? other) => ReferenceEquals(this, other);
                public override int GetHashCode() => base.GetHashCode();
            }

            public record Plain;

            public sealed record Custom
            {
                public bool Equals(Custom? other) => other is not null;
                public override int GetHashCode() => 0;
            }

            public record Base;

            public sealed record Derived : Base
            {
                public bool Equals(Derived? other) => other is not null;
                public override int GetHashCode() => 0;
            }

            public record Parent
            {
                public virtual bool Equals(Parent? other) => other?.GetType() == GetType();
                public override int GetHashCode() => 0;
            }

            public sealed record Child : Parent;

            public sealed class ChoiceFlag
            {
                public static implicit operator ChoiceFlag(bool value) => new ChoiceFlag();
                public static bool operator true(ChoiceFlag value) => true;
                public static bool operator false(ChoiceFlag value) => false;
                public static ChoiceFlag operator &(ChoiceFlag left, ChoiceFlag right) => left;
            }

            public static partial class Items
            {
                [Step]
                public sealed partial record Load
                {
                    [return: Requires<Authorized>]
                    private Item? Execute() => new Item();
                }

                [Step]
                public sealed partial record Find(int Id)
                {
                    [return: Requires<Authorized>]
                    private Result<Item> Execute() => Id > 0 ? Ok(new Item()) : Error(new Missing());
                }

                [Step]
                public sealed partial record LoadObject
                {
                    [return: Requires<Authorized>]
                    private object? Execute() => new Item();
                }

                [Step]
                public sealed partial record LoadNumber
                {
                    [return: Requires<Authorized>]
                    private int? Execute() => 1;
                }

                [Step]
                public sealed partial record LoadRole
                {
                    [return: Requires<Authorized>]
                    private string? Execute() => "reader";
                }

                [Step]
                public sealed partial record LoadSpecial
                {
                    [return: Requires<Authorized>]
                    private Special? Execute() => new Special();
                }

                [Step]
                public sealed partial record LoadValue<T>(T Value)
                {
                    [return: Requires<Authorized>]
                    private T Execute() => Value;
                }

                [Step]
                public sealed partial record Check([Ensures<Authorized>] Item? Item)
                {
                    private IStep<Unit> Execute() => IsAllowed(Item) ? Ok() : Error(new Denied());
                    private static bool IsAllowed([Proves<Authorized>] Item? item) => item is not null;
                }

                [Step]
                public sealed partial record CheckObject([Ensures<Authorized>] object? Item)
                {
                    private IStep<Unit> Execute() => IsAllowed(Item) ? Ok() : Error(new Denied());
                    private static bool IsAllowed([Proves<Authorized>] object? item) => item is not null;
                }

                [Step]
                public sealed partial record CheckNumber([Ensures<Authorized>] int? Item)
                {
                    private IStep<Unit> Execute() => IsAllowed(Item) ? Ok() : Error(new Denied());
                    private static bool IsAllowed([Proves<Authorized>] int? item) => item.HasValue;
                }

                [Step]
                public sealed partial record CheckKind([Ensures<Authorized>] RoleKind? Role)
                {
                    private IStep<Unit> Execute() => IsAllowed(Role) ? Ok() : Error(new Denied());
                    private static bool IsAllowed([Proves<Authorized>] RoleKind? role) => role.HasValue;
                }

                [Step]
                public sealed partial record CheckMark([Ensures<Authorized>] Mark? Item)
                {
                    private IStep<Unit> Execute() => IsAllowed(Item) ? Ok() : Error(new Denied());
                    private static bool IsAllowed([Proves<Authorized>] Mark? item) => item.HasValue;
                }

                [Step]
                public sealed partial record CheckSpecial([Ensures<Authorized>] Special? Item)
                {
                    private IStep<Unit> Execute() => IsAllowed(Item) ? Ok() : Error(new Denied());
                    private static bool IsAllowed([Proves<Authorized>] Special? item) => item is not null;
                }

                [Step]
                public sealed partial record Use([Requires<Authorized>] Item? Item)
                {
                    private Unit Execute() => default;
                }
            }

            public static partial class Operators
            {
                [Step]
                public sealed partial record OrNull<T>(IStep<T> Next) where T : class
                {
                    private IStep<T?> Execute() => Next.Map(value => (T?)value).OrElse(_ => Ok<T?>(null));
                }
            }

            [Step]
            public sealed partial record Operation(Item? Other, bool Flag)
            {
                private const RoleKind RoleKind = Example.RoleKind.Admin;

                private IStep<Item?> Execute() => {{body}};
                private static bool IsNull(Item? item) => item is null;
                private static bool IsValid(Item? item) => item is not null;
            }

            {{additionalSteps}}
            """);
}
