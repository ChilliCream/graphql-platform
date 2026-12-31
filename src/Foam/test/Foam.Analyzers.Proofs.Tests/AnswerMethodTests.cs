using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Checks where the answer of a method that is no step proves a condition, and that every other use of a method proves
/// nothing. Each case runs with the methods in the same project and in a referenced one.
/// </summary>
public sealed class AnswerMethodTests
{
    private const string Checks = """
        using System;
        using Foam;
        using static Foam.Flow;
        using static Checks.SExtensions;

        namespace Checks;

        public record Item(int Id);
        public sealed record Special(int Id) : Item(Id);
        public sealed record Box(Item Item);
        public sealed record NotFound(int Id);
        public sealed class Readable;
        public sealed class Writable;
        public sealed class About<T>;
        public readonly record struct Key(int Id);
        // The conversion makes another item, so a check on it says nothing about the wrapped one.
        public sealed record Wrapped(Item Item)
        {
            public static implicit operator Item(Wrapped value) => new(1);
        }

        public static class Rules
        {
            public static Predicate<Item> Delegate => SameAsFirst;

            public static bool IsOwnedBy([Proves<Readable>] this Item item, int user) => item.Id == user;
            public static bool Has<TProof>([Proves(nameof(TProof))] this Item item, int user) => item.Id == user;
            public static bool HasAny<TItem, TProof>([Proves(nameof(TProof))] TItem item, int user) => user == 1;
            public static bool IsAbout([Proves<About<string>>] this Item item, int user) => item.Id == user;
            public static bool SameAsFirst([Proves<Readable>] Item item) => item.Id == 1;
            public static bool SameAs(Item other, [Proves<Readable>] Item item) => item.Id == 1;
            public static bool Both([Proves<Readable>] Item left, [Proves<Readable>] Item right) => left.Id == 1;
            public static bool In([Proves<Readable>] in Item item) => item.Id == 1;
            public static bool ReadOnly([Proves<Readable>] ref readonly Item item) => item.Id == 1;
            public static bool Optional(int user, [Proves<Readable>] Item? item = null) => user == 1;
            public static bool Many([Proves<Readable>] params Item[] items) => items[0].Id == 1;
            public static bool Named([Proves<Readable>] this Item item, string? name) => item.Id == 1 && name is null;
            public static bool Meets([Proves<Readable>] this Item item, Func<Item, bool> rule) => rule(item);
            public static bool Meets(this Item item, Func<Item, int> rule) => true;
            public static bool Pick([Proves<Readable>] this Item item, int user) => item.Id == user;
            public static bool Pick(this Item item, string user) => item.Id == 1;
            public static bool PickObject(object item) => true;
            public static bool PickObject([Proves<Readable>] Item item) => item.Id == 1;
            public static bool PickStep([Proves<Readable>] this Item item, object value) => item.Id == 1;
            public static bool PickStep(this Item item, IStep<string> value) => true;
            public static bool OnObject([Proves<Readable>] object item) => item is Item { Id: 1 };
            public static bool OnKey([Proves<Readable>] Key key) => key.Id == 1;
            public static bool Clash([Proves<Readable>] this Item item, int user) => item.Id == user;
            // This method passes on the answer and declares nothing.
            public static bool Plain(this Item item, int user) => item.IsOwnedBy(user);
            public static bool Take(ref Item item) => true;
        }
        public static class Rules<TProof>
        {
            public static bool Allows([Proves(nameof(TProof))] Item item) => item.Id == 1;
        }
        public static class Blocks
        {
            extension([Proves<Readable>] Item item)
            {
                public bool InBlock(int user) => item.Id == user;
            }
            extension<TItem, TProof>([Proves(nameof(TProof))] TItem item) where TItem : Item
            {
                public bool InGenericBlock() => item.Id == 1;
            }
        }
        public sealed class Session(int user)
        {
            public int User => user;
            public bool Owns([Proves<Readable>] Item item) => item.Id == user;
        }
        public interface IRule { bool Allows([Proves<Readable>] Item item); }
        public sealed class Rule : IRule { public bool Allows(Item item) => item.Id == 1; }

        // In these places the attribute proves nothing. All but 'When' are FOAM408, which these tests do not look at.
        public static class Misplaced
        {
            public static bool? Maybe([Proves<Readable>] this Item item) => true;
            public static T Same<T>([Proves<Readable>] this Item item, T answer) => answer;
            public static bool Replace([Proves<Readable>] ref Item item) => true;
            public static bool Reset([Proves<Readable>] this ref Key key) { key = new(2); return true; }
            public static bool ProvedByFalse([Proves<Readable>(When = false)] this Item item) => item.Id != 1;
            public static bool ProvedByTrue([Proves<Readable>(When = true)] this Item item) => item.Id == 1;

            extension([Proves<Readable>] Item item)
            {
                public bool IsFirst => item.Id == 1;
            }
        }

        public static partial class S
        {
            [Step] public readonly partial record struct Load(int Id) { private Item Execute() => new(Id); }
            [Step] public readonly partial record struct LoadBox(int Id) { private Box Execute() => new(new(Id)); }
            [Step] public readonly partial record struct LoadSpecial(int Id) { private Special Execute() => new(Id); }
            [Step] public readonly partial record struct LoadKey(int Id) { private Key Execute() => new(Id); }
            [Step] public readonly partial record struct LoadWrapped(int Id)
            {
                private Wrapped Execute() => new(new Item(Id));
            }
            [Step] public readonly partial record struct Clash(Item Item, int User) { private bool Execute() => false; }
            [Step] public readonly partial record struct Refuse(int Id)
            {
                private Result<string> Execute() => Error(new NotFound(Id));
            }
            [Step] public readonly partial record struct Read([Requires<Readable>] Item Item)
            {
                private string Execute() => $"read {Item.Id}";
            }
            [Step] public readonly partial record struct ReadAbout([Requires<About<string>>] Item Item)
            {
                private string Execute() => $"read {Item.Id}";
            }
            [Step] public readonly partial record struct ReadAll([Requires<Readable>] Item[] Items)
            {
                private string Execute() => $"read {Items[0].Id}";
            }
            [Step] public readonly partial record struct ReadKey([Requires<Readable>] Key Key)
            {
                private string Execute() => $"read {Key.Id}";
            }
            [Step] public readonly partial record struct ReadSession([Requires<Readable>] Session Session)
            {
                private string Execute() => $"read {Session.User}";
            }
            [Step] public readonly partial record struct Write([Requires<Writable>] Item Item)
            {
                private string Execute() => $"wrote {Item.Id}";
            }
            [Step] public sealed partial record CanReadFromLibrary([Ensures<Readable>] Item Item, int User)
            {
                private IStep<Unit> Execute() => Item.IsOwnedBy(User) ? Ok() : Error(new NotFound(Item.Id));
            }
        }
        """;

    // This step stands next to every case that must fail. It builds, so a broken setup cannot pass as a caught case.
    private const string Control = """
        [Step] public sealed partial record Control(int Id)
        {
            private IStep<string> Execute()
                => from i in Load(Id)
                   from r in i.IsOwnedBy(1) ? (IStep<string>)Read(i) : Refuse(1)
                   select r;
        }
        """;

    private const string ReadElseRefuse = "(IStep<string>)Read(i) : Refuse(1)";
    private const string RefuseElseRead = "(IStep<string>)Refuse(1) : Read(i)";
    private const string Pass = "Ok() : Error(new NotFound(1))";

    // What another generator adds after Foam has read the calls.
    private const string LateOverload =
        "public static partial class Local { public static bool Late(this Item item, int value) => true; }";
    private const string LateInterface = "public sealed partial class Tag : IMarked;";
    private const string LateNearer =
        "public static partial class Local { public static bool Pick(this Item item, int user) => true; }";

    [Theory]
    [InlineData("i.IsOwnedBy(1) ? " + ReadElseRefuse)]
    [InlineData("(i.IsOwnedBy(1)) ? " + ReadElseRefuse)]
    [InlineData("!i.IsOwnedBy(1) ? " + RefuseElseRead)]
    [InlineData("i.IsOwnedBy(i.Id) && i.IsOwnedBy(1) ? " + ReadElseRefuse)]
    [InlineData("(i).IsOwnedBy(1) && !Strict ? " + ReadElseRefuse)]
    // The false branch of '||' runs when every operand is false.
    [InlineData("!i.IsOwnedBy(1) || Strict ? " + RefuseElseRead)]
    [InlineData("Strict ? (IStep<string>)Refuse(1) : i.IsOwnedBy(1) ? " + ReadElseRefuse)]
    [InlineData("i.IsOwnedBy(1) ? (Strict ? (IStep<string>)new App.Run(1, false, Other, Session, Rule) : Read(i)) "
        + ": Refuse(1)")]
    public Task Run_Should_FollowTheAnswer_When_AConditionalTestsTheCall(string result)
        => AssertFollowsAnswer(Query(result));

    [Theory]
    // An extension method, called on the item or as a static method.
    [InlineData("Rules.IsOwnedBy(i, 1) ? " + ReadElseRefuse)]
    [InlineData("Rules.IsOwnedBy((i), 1) ? " + ReadElseRefuse)]
    [InlineData("i.Clash(1) ? " + ReadElseRefuse)]
    // A generic method names the condition.
    [InlineData("i.Has<Readable>(1) ? " + ReadElseRefuse)]
    [InlineData("HasAny<Item, Readable>(i, i.Id) ? " + ReadElseRefuse)]
    [InlineData("HasAny<Item, Readable>((i), i.Id) ? " + ReadElseRefuse)]
    [InlineData("Rules<Readable>.Allows(i) ? " + ReadElseRefuse)]
    // The condition is a generic type.
    [InlineData("i.IsAbout(1) ? (IStep<string>)ReadAbout(i) : Refuse(1)")]
    // The attribute is on the receiver of an extension block.
    [InlineData("i.InBlock(1) ? " + ReadElseRefuse)]
    [InlineData("Blocks.InBlock(i, 1) ? " + ReadElseRefuse)]
    [InlineData("i.InGenericBlock<Item, Readable>() ? " + ReadElseRefuse)]
    // A method of an object.
    [InlineData("Session.Owns(i) ? " + ReadElseRefuse)]
    [InlineData("Session.Owns((i)) ? " + ReadElseRefuse)]
    [InlineData("Rule.Allows(i) ? " + ReadElseRefuse)]
    // A method of the composition.
    [InlineData("IsFirstItem(i) ? " + ReadElseRefuse)]
    // The overload that takes an item is the only one that can be chosen.
    [InlineData("i.Pick(1) ? " + ReadElseRefuse)]
    [InlineData("PickObject(i) ? " + ReadElseRefuse)]
    [InlineData("i.Meets(x => x.Id == 1) ? " + ReadElseRefuse)]
    public Task Run_Should_FollowTheAnswer_When_AnyKindOfMethodGivesIt(string result)
        => AssertFollowsAnswer(Query(result));

    [Theory]
    [InlineData("i.IsOwnedBy(user: 1) ? " + ReadElseRefuse)]
    [InlineData("Rules.IsOwnedBy(user: 1, item: i) ? " + ReadElseRefuse)]
    [InlineData("SameAs(Other, i) ? " + ReadElseRefuse)]
    [InlineData("SameAs(item: i, other: Other) ? " + ReadElseRefuse)]
    [InlineData("Optional(item: i, user: i.Id) ? " + ReadElseRefuse)]
    [InlineData("Both(i, Other) ? " + ReadElseRefuse)]
    [InlineData("Both(i, Other) ? (IStep<string>)Read(Other) : Refuse(1)")]
    [InlineData("i.Named(null) ? " + ReadElseRefuse)]
    [InlineData("In(i) ? " + ReadElseRefuse)]
    // The value keeps its identity.
    [InlineData("OnObject(i) ? " + ReadElseRefuse)]
    [InlineData("OnObject((object)i) ? " + ReadElseRefuse)]
    [InlineData("i!.IsOwnedBy(1) ? " + ReadElseRefuse)]
    public Task Run_Should_FollowTheAnswer_When_TheCallPassesTheValue(string result)
        => AssertFollowsAnswer(Query(result));

    [Theory]
    [InlineData("from i in Load(Id) let ok = i.IsOwnedBy(1) from r in ok ? " + ReadElseRefuse + " select r")]
    [InlineData("from i in Load(Id) let ok = (i.IsOwnedBy(1)) from r in !ok ? " + RefuseElseRead + " select r")]
    [InlineData("from i in Load(Id) let ok = i.IsOwnedBy(1) let b = ok from r in b && !Strict ? " + ReadElseRefuse
        + " select r")]
    [InlineData("from i in Load(Id) let j = i from r in j.IsOwnedBy(1) ? " + ReadElseRefuse + " select r")]
    [InlineData("from b in LoadBox(Id) let i = b.Item from r in i.IsOwnedBy(1) ? " + ReadElseRefuse + " select r")]
    [InlineData("from i in LoadSpecial(Id) from r in i.IsOwnedBy(1) ? " + ReadElseRefuse + " select r")]
    [InlineData("from i in LoadKey(Id) from r in OnKey(i) ? (IStep<string>)ReadKey(i) : Refuse(1) select r")]
    [InlineData("Load(Id).Then(i => In(in i) ? " + ReadElseRefuse + ")")]
    [InlineData("Load(Id).Then(i => ReadOnly(in i) ? " + ReadElseRefuse + ")")]
    [InlineData("Load(Id).Then(i => i.IsOwnedBy(Session.User) ? " + ReadElseRefuse + ")")]
    [InlineData("Load(Id).Then(i => i is { Id: > 0 } j && j.IsOwnedBy(1) ? (IStep<string>)Read(j) : Refuse(1))")]
    [InlineData("from b in LoadBox(Id) from i in Load(Id) from r in i.Meets(_ => b.Item.Id == 1) ? " + ReadElseRefuse
        + " select r")]
    // The value is an input of the composition.
    [InlineData("Other.IsOwnedBy(1) ? (IStep<string>)Read(Other) : Refuse(1)")]
    [InlineData("this.Other.IsOwnedBy(1) ? (IStep<string>)Read(Other) : Refuse(1)")]
    [InlineData("Session.Owns(Other) ? (IStep<string>)Read(Other) : Refuse(1)")]
    [InlineData("Other.InBlock(1) ? (IStep<string>)Read(Other) : Refuse(1)")]
    public Task Run_Should_FollowTheAnswer_When_TheValueHasAnyName(string plan) => AssertFollowsAnswer(plan);

    [Theory]
    [InlineData("from i in Load(Id) where i.IsOwnedBy(1) ? " + Pass + " from r in Read(i) select r")]
    [InlineData("Load(Id).Do(i => i.IsOwnedBy(1) ? " + Pass + ").Then(i => Read(i))")]
    [InlineData("from i in Load(Id) from t in LoadBox(i.Id) let j = t.Item from r in j.IsOwnedBy(1) && i.IsOwnedBy(1) "
        + "? Read(j).Then(_ => Read(i)) : Refuse(1) select r")]
    [InlineData("Load(Id).Then(i => ForEach(new[] { i }, x => x.IsOwnedBy(1) ? (IStep<string>)Read(x) : Refuse(1)))"
        + ".Then(all => Ok(all[0]))")]
    // A composition tests the answer for its caller.
    [InlineData("from i in Load(Id) where CanReadFromLibrary(i, 1) from r in Read(i) select r")]
    [InlineData("from i in Load(Id) where App.S.CanRead(i, 1) from r in Read(i) select r")]
    [InlineData("from i in Load(Id) where App.S.CanReadAfterLoad(i, 1) from r in Read(i) select r")]
    public Task Run_Should_FollowTheAnswer_When_TheTestCoversTheRead(string plan) => AssertFollowsAnswer(plan);

    [Theory]
    // The other branch runs, or another operand decides.
    [InlineData("i.IsOwnedBy(1) ? " + RefuseElseRead)]
    [InlineData("!i.IsOwnedBy(1) ? " + ReadElseRefuse)]
    [InlineData("i.IsOwnedBy(1) || Strict ? " + ReadElseRefuse)]
    // Only the call itself counts, alone or as an operand.
    [InlineData("i.IsOwnedBy(1) & !Strict ? " + ReadElseRefuse)]
    [InlineData("i.IsOwnedBy(1) == true ? " + ReadElseRefuse)]
    [InlineData("i.IsOwnedBy(1) is true ? " + ReadElseRefuse)]
    [InlineData("i?.IsOwnedBy(1) == true ? " + ReadElseRefuse)]
    [InlineData("(Strict ? i.IsOwnedBy(1) : true) ? " + ReadElseRefuse)]
    public void Link_Should_RequireTheCheck_When_TheAnswerDoesNotDecide(string result)
        => AssertFails(Query(result), "FOAM401");

    [Theory]
    // The method declares nothing, or another condition.
    [InlineData("i.Plain(1) ? " + ReadElseRefuse)]
    [InlineData("i.Has<Writable>(1) ? " + ReadElseRefuse)]
    [InlineData("Rules<Writable>.Allows(i) ? " + ReadElseRefuse)]
    [InlineData("i.InGenericBlock<Item, Writable>() ? " + ReadElseRefuse)]
    // C# calls the method of the class, and only the one of the interface has the attribute.
    [InlineData("new Checks.Rule().Allows(i) ? " + ReadElseRefuse)]
    // C# selects an overload without the attribute.
    [InlineData("i.Pick(\"1\") ? " + ReadElseRefuse)]
    [InlineData("PickObject((object)i) ? " + ReadElseRefuse)]
    [InlineData("i.Meets(x => x.Id) ? " + ReadElseRefuse)]
    // The composition is an 'IStep<string>' only once its other part is generated.
    [InlineData("i.PickStep(this) ? " + ReadElseRefuse)]
    // The answer of a delegate, of a nullable bool, of a type parameter and of a property does not count.
    [InlineData("Rules.Delegate(i) ? " + ReadElseRefuse)]
    [InlineData("i.Maybe() == true ? " + ReadElseRefuse)]
    [InlineData("i.Same<bool>(true) ? " + ReadElseRefuse)]
    [InlineData("i.IsFirst ? " + ReadElseRefuse)]
    // A method has no 'When'.
    [InlineData("i.ProvedByFalse() ? " + ReadElseRefuse)]
    [InlineData("i.ProvedByFalse() ? " + RefuseElseRead)]
    [InlineData("i.ProvedByTrue() ? " + ReadElseRefuse)]
    public void Link_Should_RequireTheCheck_When_TheMethodDoesNotProveTheCondition(string result)
        => AssertFails(Query(result), "FOAM401");

    [Theory]
    [InlineData("Other.IsOwnedBy(1) ? " + ReadElseRefuse)]
    [InlineData("SameAs(i, Other) ? " + ReadElseRefuse)]
    [InlineData("SameAs(other: i, item: Other) ? " + ReadElseRefuse)]
    [InlineData("new Item(i.Id).IsOwnedBy(1) ? " + ReadElseRefuse)]
    [InlineData("OnObject(OnKey(new Key(1)) ? i : Other) ? " + ReadElseRefuse)]
    // The call passes no value for the input, or C# puts the item into an array.
    [InlineData("Optional(1) ? " + ReadElseRefuse)]
    [InlineData("Many(i) ? " + ReadElseRefuse)]
    public void Link_Should_RequireTheCheck_When_TheMethodChecksAnotherValue(string result)
        => AssertFails(Query(result), "FOAM401");

    [Theory]
    [InlineData("from i in Load(Id) from j in Load(Id) from r in j.IsOwnedBy(1) ? " + ReadElseRefuse + " select r")]
    [InlineData("from i in Load(Id) let ok = Other.IsOwnedBy(1) from r in ok ? " + ReadElseRefuse + " select r")]
    // The answer was computed or passed on.
    [InlineData("from i in Load(Id) let ok = !i.IsOwnedBy(1) from r in ok ? " + ReadElseRefuse + " select r")]
    [InlineData("Load(Id).Map(i => i.IsOwnedBy(1)).Then(ok => ok ? (IStep<string>)Read(Other) : Refuse(1))")]
    [InlineData("Load(Id).Then(i => i.IsOwnedBy(1) is var ok && ok ? " + ReadElseRefuse + ")")]
    [InlineData("from i in Load(Id) where i.IsOwnedBy(1) ? Ok() : Ok() from r in Read(i) select r")]
    // The value is another object in each call.
    [InlineData("from i in LoadWrapped(Id) from r in Rules.IsOwnedBy(i, 1) ? " + ReadElseRefuse + " select r")]
    [InlineData("from b in LoadBox(Id) from r in b.Item.IsOwnedBy(1) ? (IStep<string>)Read(b.Item) : Refuse(1) "
        + "select r")]
    // The type of the value of a step decides the overload.
    [InlineData("from b in LoadBox(Id) from i in Load(Id) from r in i.Meets(_ => b.Item.Id) ? " + ReadElseRefuse
        + " select r")]
    public void Link_Should_RequireTheCheck_When_TheAnswerIsAboutAnotherValue(string plan)
        => AssertFails(plan, "FOAM401");

    [Theory]
    [InlineData("i.IsOwnedBy(1) && (i = Other).Id == 1 ? " + ReadElseRefuse)]
    [InlineData("(i = Other).Id == 1 && i.IsOwnedBy(1) ? " + ReadElseRefuse)]
    [InlineData("i.IsOwnedBy(1) && Take(ref i) ? " + ReadElseRefuse)]
    [InlineData("Replace(ref i) ? " + ReadElseRefuse)]
    public void Link_Should_RequireTheCheck_When_TheValueIsWritten(string result)
        => AssertFails($"Load(Id).Then(i => {result})", "FOAM201, FOAM401");

    [Fact]
    public void Link_Should_RequireTheCheck_When_TheMethodTakesAStructByReference()
        => AssertFails("LoadKey(Id).Then(i => i.Reset() ? (IStep<string>)ReadKey(i) : Refuse(1))", "FOAM201, FOAM403");

    [Theory]
    // No step establishes the condition on a value of this type.
    [InlineData("from i in Load(Id) from r in i.IsOwnedBy(1) ? (IStep<string>)Write(i) : Refuse(1) select r")]
    [InlineData("Session.Owns((Other)) ? (IStep<string>)ReadSession(Session) : Refuse(1)")]
    [InlineData("from i in Load(Id) from r in Session.Owns((i)) ? (IStep<string>)ReadSession(Session) : Refuse(1) "
        + "select r")]
    // An input with 'params' proves nothing, also when the call passes an array.
    [InlineData("Load(Id).Map(i => new[] { i }).Then(all => Many(all) ? (IStep<string>)ReadAll(all) : Refuse(1))")]
    // C# boxes the struct, so the method checks another value.
    [InlineData("from i in LoadKey(Id) from r in OnObject(i) ? (IStep<string>)ReadKey(i) : Refuse(1) select r")]
    public void Link_Should_ReportTheMissingCheck_When_NoStepProvesTheCondition(string plan)
        => AssertFails(plan, "FOAM403");

    [Fact]
    public void Link_Should_RequireTheCheck_When_AStepTakesOverTheCall()
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = CreateTest(Caller(Query("Clash(i, 1) ? " + ReadElseRefuse)), EmitChecks(fromReference)).Run();

            // assert
            Assert.Equal("FOAM401", Ids(result));
            // C# rejects the step as a condition.
            Assert.Contains(CSharpErrors(result), static issue => issue.Id == "CS0029");
        }
    }

    [Theory]
    [InlineData("i.Tagged(\"x\") ? " + ReadElseRefuse)]
    [InlineData("Local.Tagged(value: \"x\", item: i) ? " + ReadElseRefuse)]
    public void Link_Should_RequireTheCheck_When_AnOverloadTakesATypeOfAnotherGenerator(string result)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // arrange
            var test = CreateTest(
                Caller(Query(result)) + "\n" + Control + """

                public static class Local
                {
                    public static bool Tagged([Proves<Readable>] this Item item, object value) => item.Id == 1;
                    public static bool Tagged(this Item item, Tag value) => true;
                }
                """,
                EmitChecks(fromReference));

            // act
            var run = AddGenerated(
                test.Run(allowAuthoredErrors: true),
                "public sealed class Tag { public static implicit operator Tag(string name) => new(); }");

            // assert
            Assert.Equal("FOAM401", Ids(run));
            Assert.Empty(CSharpErrors(run));
        }
    }

    [Theory]
    // Another generator adds an overload that fits better and proves nothing, or another condition or value.
    [InlineData("i.Late(1) ? " + ReadElseRefuse, "i.Late(1)", LateOverload)]
    [InlineData("!(Local.Late(value: 1, item: i)) ? " + RefuseElseRead, "Local.Late(value: 1, item: i)", LateOverload)]
    [InlineData(
        "i.Late(1) ? " + ReadElseRefuse,
        "i.Late(1)",
        "public static partial class Local { public static bool Late([Proves<Writable>] this Item item, int value) "
            + "=> true; }")]
    [InlineData(
        "Local.Same(i, Other) ? " + ReadElseRefuse,
        "Local.Same(i, Other)",
        "public static partial class Local { public static bool Same(Item item, [Proves<Readable>] Item other) "
            + "=> true; }")]
    // It adds a method with the same inputs in a nearer namespace, so a cast does not help.
    [InlineData("i.Pick((int)1) ? " + ReadElseRefuse, "i.Pick((int)1)", LateNearer)]
    // It completes a type, so another overload fits better.
    [InlineData("i.Marked(new Tag()) ? " + ReadElseRefuse, "i.Marked(new Tag())", LateInterface)]
    public Task Analyze_Should_RejectTheCall_When_AnotherGeneratorChangesTheMethod(
        string result,
        string call,
        string generated)
        => AssertRejectsTheFinalMethod(Query(result), call, generated);

    [Theory]
    [InlineData("from i in Load(Id) let ok = i.Late(1) from r in ok ? " + ReadElseRefuse + " select r", LateOverload)]
    [InlineData(
        "from i in Load(Id) let ok = i.Late(1) let b = ok where b && !Strict ? " + Pass + " from r in Read(i) select r",
        LateOverload)]
    [InlineData("from i in Load(Id) let ok = i.Marked(new Tag()) from r in ok ? " + ReadElseRefuse + " select r",
        LateInterface)]
    public Task Analyze_Should_RejectTheCall_When_AVariableHasTheAnswer(string plan, string generated)
        => AssertRejectsTheFinalMethod(
            plan,
            generated == LateOverload ? "i.Late(1)" : "i.Marked(new Tag())",
            generated);

    [Theory]
    // The generated overload does not win.
    [InlineData("i.Late(1L) ? " + ReadElseRefuse, LateOverload)]
    [InlineData("i.Late((object)1) ? " + ReadElseRefuse, LateOverload)]
    [InlineData("i.Marked((object)new Tag()) ? " + ReadElseRefuse, LateInterface)]
    [InlineData("Rules.Pick(i, 1) ? " + ReadElseRefuse, LateNearer)]
    // It wins and has the same proof.
    [InlineData(
        "i.Late(1) ? " + ReadElseRefuse,
        "public static partial class Local { public static bool Late([Proves<Readable>] this Item item, int value) "
            + "=> true; }")]
    [InlineData(
        "i.Late(1) ? " + ReadElseRefuse,
        "public static partial class Local { public static bool Late<T>("
            + "[Proves<Writable>, Proves<Readable>] this Item item, T value) => true; }")]
    // It wins and proves the condition on another input, which takes the same value.
    [InlineData(
        "Local.Same(i, (i)) ? " + ReadElseRefuse,
        "public static partial class Local { public static bool Same(Item item, [Proves<Readable>] Item other) "
            + "=> true; }")]
    // The plan does not use the answer as a proof.
    [InlineData("i.Late(1) || Strict ? (IStep<string>)Refuse(1) : Refuse(2)", LateOverload)]
    public async Task Analyze_Should_AcceptTheCall_When_TheFinalMethodHasTheProof(string result, string generated)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var run = RunWithGenerated(Query(result), generated, fromReference);

            // assert
            run.AssertValid();
            Assert.Empty(await AnalyzeCallerAsync(run));
        }
    }

    [Fact]
    public async Task Analyze_Should_StaySilent_When_CSharpReportsAnErrorBeforeTheCall()
    {
        // act
        var run = AddGenerated(
            CreateTest(
                """
                [Step] public sealed partial record Run
                {
                    private IStep<string> Execute()
                        => from i in Load(Missing)
                           from r in i.Late(1) ? (IStep<string>)Read(i) : Refuse(1)
                           select r;
                }
                public static partial class Local
                {
                    public static bool Late([Proves<Readable>] this Item item, object value) => item.Id == 1;
                }
                """,
                checks: null).Run(allowAuthoredErrors: true),
            LateOverload);

        // assert
        Assert.Contains("__FoamCountedAnswers", run.GetSource("Foam.PlanNodes.App.Run.0"));
        // The copy in the plan repeats the error.
        Assert.Equal(["CS0103"], CSharpErrors(run).Select(static issue => issue.Id).Distinct());
        Assert.Empty(await AnalyzeCallerAsync(run));
    }

    [Theory]
    [InlineData("Refuse(1)", "")]
    // The other checks of the composition still run.
    [InlineData("Load(Id).Then(i => Refuse(i.Id))", "FOAM206")]
    public async Task Analyze_Should_IgnoreTheMember_When_TheCompositionDeclaresTheNameOfTheRecord(
        string plan,
        string expected)
    {
        // act
        var run = CreateTest(
            $$"""
            [Step] public sealed partial record Run(int Id)
            {
                private const string __FoamCountedAnswers = "x";
                private static Checks.S.Load Load(int id) => new(id + 1);
                private IStep<string> Execute() => {{plan}};
            }
            """,
            checks: null).Run();

        // assert
        Assert.Empty(CSharpErrors(run));
        Assert.Equal(expected, string.Join(", ", (await AnalyzeCallerAsync(run)).Select(static issue => issue.Id)));
    }

    [Fact]
    public async Task Analyze_Should_AcceptTheCall_When_TheCompositionIsAWrapperOrRecursive()
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var run = CreateTest(
                """
                [Step] public sealed partial record Guarded<T>(IStep<T> Next, Item Item)
                {
                    private IStep<T> Execute()
                        => from _ in Item.Has<Readable>(1) ? Ok() : Error(new NotFound(1))
                           from value in Next
                           select value;
                }
                [Step] public sealed partial record Again(int Id)
                {
                    private IStep<string> Execute()
                        => from i in Load(Id)
                           from r in i.IsOwnedBy(1) ? (IStep<string>)Read(i) : new App.Again(1)
                           select r;
                }
                """,
                EmitChecks(fromReference)).Run();

            // assert
            run.AssertValid();
            Assert.Empty(await AnalyzeCallerAsync(run));
            Assert.Contains("__FoamCountedAnswers", run.GetSource("Foam.PlanNodes.App.Guarded.1"));
            Assert.Contains("__FoamCountedAnswers", run.GetSource("Foam.PlanNodes.App.Again.0"));
        }
    }

    [Theory]
    [InlineData("from i in Load(Id) from r in Read(i) select r")]
    [InlineData("from i in Load(Id) from r in i.Plain(1) ? (IStep<string>)Refuse(1) : Refuse(2) select r")]
    public void Generate_Should_WriteNoAnswer_When_ThePlanCountsNone(string plan)
    {
        // act
        var run = CreateTest(Caller(plan) + "\n" + Control, checks: null).Run();

        // assert
        Assert.DoesNotContain("__FoamCountedAnswers", run.GetSource("Foam.PlanNodes.App.Run.0"));
        Assert.Contains("__FoamCountedAnswers", run.GetSource("Foam.PlanNodes.App.Control.0"));
    }

    [Theory]
    [InlineData("Load(Id).Then(i => Rules.IsOwnedBy((dynamic)i, 1) ? " + ReadElseRefuse + ")")]
    [InlineData("Load(Id).Then(i => Rules.IsOwnedBy(i, (dynamic)1) ? " + ReadElseRefuse + ")")]
    public void Link_Should_RequireTheCheck_When_TheCallIsDynamic(string plan)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // arrange
            var test = CreateTest(Caller(plan) + "\n" + Control, EmitChecks(fromReference));
            test.AddReference(
                MetadataReference.CreateFromFile(
                    typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location));
            test.AddReference(
                MetadataReference.CreateFromFile(typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly.Location));

            // act
            var result = test.Run();

            // assert
            Assert.Equal("FOAM401", Ids(result));
            Assert.Empty(CSharpErrors(result));
        }
    }

    [Theory]
    [InlineData("i.IsOwnedBy(1) ? " + RefuseElseRead)]
    [InlineData("i.IsOwnedBy(1) || Strict ? " + ReadElseRefuse)]
    public void Link_Should_NameTheAnswer_When_TheCallDoesNotTestIt(string result)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var run = CreateTest(Caller(Query(result)), EmitChecks(fromReference)).Run();

            // assert
            Assert.Contains(
                "'i.IsOwnedBy(1)' proves 'Readable' only when its answer is 'true'. "
                    + "Test the answer in a conditional, alone or as an operand of '&&'.",
                Assert.Single(run.GeneratorDiagnostics).GetMessage());
        }
    }

    [Theory]
    [InlineData("Item.IsOwnedBy(User) ? " + Pass, "")]
    [InlineData("!Item.IsOwnedBy(User) ? " + Pass, "FOAM402")]
    [InlineData("Item.IsOwnedBy(User) ? Ok() : Ok()", "FOAM402")]
    [InlineData("Item.Plain(User) ? " + Pass, "FOAM402")]
    [InlineData("new Item(1).IsOwnedBy(User) ? " + Pass, "FOAM402")]
    public void Link_Should_VerifyThePromise_When_ACompositionTestsTheAnswer(string plan, string expected)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = CreateTest(
                $$"""
                [Step] public sealed partial record Run([Ensures<Readable>] Item Item, int User)
                {
                    private IStep<Unit> Execute() => {{plan}};
                }
                """,
                EmitChecks(fromReference)).Run();

            // assert
            Assert.Equal(expected, Ids(result));
            Assert.Empty(CSharpErrors(result));
        }
    }

    [Fact]
    public void Link_Should_CheckTheCallerAgain_When_TheMethodInAnotherFileChanges()
    {
        // arrange
        const string method = "IsOwnedBy([Proves<Readable>] this Item item, int user) => item.Id == user;";
        var test = CreateTest(
            """
            [Step] public sealed partial record Run([Ensures<Readable>] Item Item, int User)
            {
                private IStep<Unit> Execute() => Item.IsOwnedBy(User) ? Ok() : Error(new NotFound(1));
            }
            """,
            checks: null);
        test.Run().AssertValid();

        // act
        var body = Edit(method.Replace("== user", "== user + 1", StringComparison.Ordinal));
        var removed = Edit(method.Replace("[Proves<Readable>] ", "", StringComparison.Ordinal));
        var restored = Edit(method);

        // assert
        body.AssertValid();
        // The step in the file of the method relies on it too.
        Assert.Equal("FOAM402, FOAM402", Ids(removed));
        Assert.Contains(
            removed.GeneratorDiagnostics,
            static issue => issue.GetMessage().StartsWith("'Run' does not establish 'Readable'", StringComparison.Ordinal));
        restored.AssertValid();
        foreach (var run in new[] { body, removed, restored })
        {
            Assert.All(
                run.Result.TrackedSteps["Foam.Leaf"].SelectMany(static step => step.Outputs),
                static output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
        }

        RunResult Edit(string changed)
        {
            Assert.Contains(method, Checks, StringComparison.Ordinal);
            test.Replace("Checks.cs", Checks.Replace(method, changed, StringComparison.Ordinal));
            return test.Run();
        }
    }

    [Theory]
    [InlineData("static bool M([Proves<Readable>] Item item) => true;")]
    [InlineData("static bool M<T>([Proves(nameof(T))] in Item item) => true;")]
    [InlineData("static bool M([Proves<Readable>] ref readonly Item item) => true;")]
    [InlineData("bool M([Proves<Readable>] Item item) => true;")]
    [InlineData("interface IRule { bool M([Proves<Readable>] Item item); }")]
    [InlineData("static bool M([param: Proves<Readable>] Item item) => true;")]
    [InlineData("static bool M([Proves<Readable>] Item item, params Item[] others) => true;")]
    public async Task Analyze_Should_AcceptTheProof_When_TheMethodReturnsABool(string member)
        => Assert.Empty(await AnalyzeAsync(member));

    [Theory]
    [InlineData(
        "static string M([Proves<Readable>] Item item) => \"\";",
        "'M' declares 'Proves' on 'item', but it returns 'string', not 'bool'.")]
    [InlineData(
        "static bool? M([Proves<Readable>] Item item) => true;",
        "'M' declares 'Proves' on 'item', but it returns 'bool?', not 'bool'.")]
    [InlineData(
        "static System.Threading.Tasks.Task<bool> M([Proves<Readable>] Item item) => null!;",
        "'M' declares 'Proves' on 'item', but it returns 'Task<bool>', not 'bool'.")]
    [InlineData(
        "static void M([Proves<Readable>] Item item) { }",
        "'M' declares 'Proves' on 'item', but it returns 'void', not 'bool'.")]
    [InlineData(
        "static T M<T>([Proves<Readable>] Item item, T answer) => answer;",
        "'M' declares 'Proves' on 'item', but it returns 'T', not 'bool'.")]
    [InlineData(
        "ref bool M([Proves<Readable>] Item item) => throw null!;",
        "'M' declares 'Proves' on 'item', but it returns 'ref bool', not 'bool'.")]
    [InlineData(
        "static bool M([Proves<Readable>] ref Item item) => true;",
        "'M' declares 'Proves' on 'item', but the method can replace that value.")]
    [InlineData(
        "static bool M([Proves<Readable>] out Item item) { item = null!; return true; }",
        "'M' declares 'Proves' on 'item', but the method can replace that value.")]
    [InlineData(
        "static bool M([Proves<Readable>] params Item[] items) => true;",
        "'M' declares 'Proves' on 'items', but Foam does not follow a 'params' input.")]
    [InlineData(
        "[return: Proves<Readable>] static Item M() => new(1);",
        "'M' is no step, and Foam reads 'return: Proves' only on a leaf.")]
    [InlineData(
        "static Item P { [return: Proves<Readable>] get => new(1); }",
        "'P' is no step, and Foam reads 'return: Proves' only on a leaf.")]
    [InlineData(
        "static System.Func<Item> M() => [return: Proves<Readable>] () => new(1);",
        "A lambda is no step, and Foam reads 'return: Proves' only on a leaf.")]
    [InlineData(
        "delegate bool M([Proves<Readable>] Item item);",
        "'Proves' on 'item' has no effect, because Foam follows only the answer of a method.")]
    [InlineData(
        "bool this[[Proves<Readable>] Item item] => true;",
        "'Proves' on 'item' has no effect, because Foam follows only the answer of a method.")]
    [InlineData(
        "static bool M(Item item) { return N(item); bool N([Proves<Readable>] Item inner) => true; }",
        "'Proves' on 'inner' has no effect, because Foam follows only the answer of a method.")]
    [InlineData(
        "static System.Func<Item, bool> M() => ([Proves<Readable>] Item inner) => true;",
        "'Proves' on 'inner' has no effect, because Foam follows only the answer of a method.")]
    [InlineData(
        "class C([Proves<Readable>] Item item) { public Item I => item; }",
        "'Proves' on 'item' has no effect, because Foam follows only the answer of a method.")]
    [InlineData(
        "Item P { get => new(1); [param: Proves<Readable>] set { } }",
        "'Proves' on 'value' has no effect, because Foam follows only the answer of a method.")]
    [InlineData(
        "Item P { get => new(1); [param: Proves<Readable>] init { } }",
        "'Proves' on 'value' has no effect, because Foam follows only the answer of a method.")]
    [InlineData(
        "Item this[int index] { [param: Proves<Readable>] set { } }",
        "'Proves' on 'value' has no effect, because Foam follows only the answer of a method.")]
    [InlineData(
        "event System.Action E { [param: Proves<Readable>] add { } remove { } }",
        "'Proves' on 'value' has no effect, because Foam follows only the answer of a method.")]
    [InlineData(
        "event System.Action E { add { } [param: Proves<Readable>] remove { } }",
        "'Proves' on 'value' has no effect, because Foam follows only the answer of a method.")]
    public async Task Analyze_Should_RejectTheProof_When_FoamFollowsNoAnswer(string member, string message)
        => AssertMisplaced(message, await AnalyzeAsync(member));

    [Theory]
    [InlineData("extension([Proves<Readable>] Item item) { public bool IsFirst() => item.Id == 1; }", null)]
    [InlineData(
        "extension([Proves<Readable>] Item item) { public bool M() => true; } "
            + "extension(Item item) { public static bool Any() => true; }",
        null)]
    [InlineData(
        "extension([Proves<Readable>] Item item) { public bool M() => true; public static bool Any() => true; }",
        "The extension block declares 'Proves' on 'item', but 'Any' is static and does not take that value.")]
    [InlineData(
        "extension([Proves<Readable>] Item) { public static bool Any() => true; }",
        "The extension block declares 'Proves' on its receiver, but 'Any' is static and does not take that value.")]
    [InlineData(
        "extension([Proves<Readable>] Item item) { public bool M() => true; public string Name => \"\"; }",
        "The extension block declares 'Proves' on 'item', but 'Name' is no method that returns 'bool'.")]
    [InlineData(
        "extension([Proves<Readable>] Item item) { public string Text() => \"\"; }",
        "The extension block declares 'Proves' on 'item', but 'Text' is no method that returns 'bool'.")]
    [InlineData(
        "extension([Proves<Readable>] ref Key key) { public bool M() => true; }",
        "The extension block declares 'Proves' on 'key', but the method can replace that value.")]
    public async Task Analyze_Should_CheckEveryMember_When_TheProofIsOnAnExtensionBlock(string block, string? message)
    {
        // act
        var issues = await AnalyzeAsync("}\npublic static class Extensions { " + block);

        // assert
        if (message is null)
        {
            Assert.Empty(issues);
            return;
        }
        AssertMisplaced(message, issues);
    }

    private static async Task<Diagnostic[]> AnalyzeAsync(string member)
    {
        var run = new CompilationTest(
            $$"""
            using Foam;

            namespace App;

            public sealed record Item(int Id);
            public readonly record struct Key(int Id);
            public sealed class Readable;
            [Step] public readonly partial record struct IsReadable([Proves<Readable>(When = true)] Item Item)
            {
                private bool Execute() => Item.Id == 1;
            }
            public static partial class S
            {
                [Step] public readonly partial record struct Load(int Id)
                {
                    [return: Proves<Readable>] private Item Execute() => new(Id);
                }
            }
            public class Host { {{member}} }
            """).Run();
        Assert.Empty(CSharpErrors(run));
        return await run.AnalyzeAsync();
    }

    private static void AssertMisplaced(string message, Diagnostic[] issues)
    {
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM408", DiagnosticSeverity.Error), (issue.Id, issue.Severity));
        Assert.Equal(
            message + " Declare it on an input of a method or leaf that returns 'bool'. See "
                + "https://chillicream.com/docs/foam/diagnostics/foam408 or docs/diagnostics/foam408.md in the Foam "
                + "package.",
            issue.GetMessage());
        Assert.Equal(
            "Proves<Readable>",
            issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
    }

    private static string Query(string result) => $"from i in Load(Id) from r in {result} select r";

    private static async Task AssertFollowsAnswer(string plan)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var outcome = await ExecuteAsync(Caller(plan), fromReference);

            // assert
            Assert.Equal(("read 1", "refused"), outcome);
        }
    }

    private static void AssertFails(string plan, string expected)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = CreateTest(Caller(plan) + "\n" + Control, EmitChecks(fromReference)).Run();

            // assert
            Assert.Equal(expected, Ids(result));
            Assert.Empty(CSharpErrors(result));
        }
    }

    private static string Caller(string plan)
        => $$"""
        [Step] public sealed partial record Run(int Id, bool Strict, Item Other, Session Session, IRule Rule)
        {
            private IStep<string> Execute() => {{plan}};

            private static bool IsFirstItem([Proves<Readable>] Item item) => item.Id == 1;
        }
        public static partial class S
        {
            [Step] public sealed partial record CanRead([Ensures<Readable>] Item Item, int User)
            {
                private IStep<Unit> Execute() => Item.IsOwnedBy(User) ? Ok() : Error(new NotFound(Item.Id));
            }
            [Step] public sealed partial record CanReadAfterLoad([Ensures<Readable>] Item Item, int User)
            {
                private IStep<Unit> Execute()
                    => from other in Load(User)
                       let ok = Item.IsOwnedBy(User)
                       where ok && other.Id == 1 ? Ok() : Error(new NotFound(Item.Id))
                       select default(Unit);
            }
        }
        """;

    private static async Task<(string Allowed, string Refused)> ExecuteAsync(string source, bool fromReference)
    {
        source += """

            public static class Probe
            {
                public static async System.Threading.Tasks.Task<string> Execute(int id)
                    => await new StepExecutor().ExecuteAsync(new Run(id, false, new(id), new(1), new Rule())) switch
                    {
                        string text => text,
                        _ => "refused"
                    };
            }
            """;
        var checks = fromReference ? new CompilationTest(Checks, "Checks").Run() : null;
        var run = CreateTest(source, checks?.EmitReference()).Run();
        run.AssertValid();
        Assert.Empty(await AnalyzeCallerAsync(run));

        var context = new AssemblyLoadContext(nameof(AnswerMethodTests), isCollectible: true);
        try
        {
            if (checks is not null)
            {
                Load(context, checks);
            }
            var probe = Load(context, run).GetType("App.Probe", throwOnError: true)!.GetMethod("Execute")!;
            return (await (Task<string>)probe.Invoke(null, [1])!, await (Task<string>)probe.Invoke(null, [2])!);
        }
        finally
        {
            context.Unload();
        }

        static System.Reflection.Assembly Load(AssemblyLoadContext context, RunResult result)
        {
            using var image = new MemoryStream();
            Assert.True(result.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
            image.Position = 0;
            return context.LoadFromStream(image);
        }
    }

    private static CompilationTest CreateTest(string source, MetadataReference? checks)
    {
        source = """
            using Foam;
            using Checks;
            using static Foam.Flow;
            using static Checks.Misplaced;
            using static Checks.Rules;
            using static Checks.SExtensions;

            namespace App;

            """ + source;
        var test = new CompilationTest(source, reference: checks);
        if (checks is null)
        {
            test.Add(Checks, "Checks.cs");
        }
        return test;
    }

    private static async Task AssertRejectsTheFinalMethod(string plan, string call, string generated)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var run = RunWithGenerated(plan, generated, fromReference);

            // assert
            Assert.Empty(CSharpErrors(run));
            Assert.Empty(run.GeneratorDiagnostics);
            var issue = Assert.Single(await AnalyzeCallerAsync(run));
            Assert.Equal(("FOAM206", DiagnosticSeverity.Error), (issue.Id, issue.Severity));
            Assert.StartsWith(
                $"'{call}' in 'global::App.Run' binds to the wrong operation. C# selects 'App.Local.",
                issue.GetMessage(),
                StringComparison.Ordinal);
            Assert.Contains(
                "', whose answer does not prove 'Readable' on 'i'. Before the generated code existed, C# selected "
                    + "another method. Cast the arguments to the input types of the method that declares 'Proves', or "
                    + "call it through its class.",
                issue.GetMessage(),
                StringComparison.Ordinal);
        }
    }

    // The checks also declare misplaced proofs.
    private static async Task<Diagnostic[]> AnalyzeCallerAsync(RunResult run)
        => [.. (await run.AnalyzeAsync()).Where(static issue => issue.Id != "FOAM408")];

    private static RunResult RunWithGenerated(string plan, string generated, bool fromReference)
        => AddGenerated(
            CreateTest(
                Caller(plan) + """

                public interface IMarked;
                public sealed partial class Tag;
                public static partial class Local
                {
                    public static bool Late([Proves<Readable>] this Item item, object value) => item.Id == 1;
                    public static bool Same([Proves<Readable>] Item item, object other) => item.Id == 1;
                    public static bool Marked([Proves<Readable>] this Item item, object value) => item.Id == 1;
                    public static bool Marked(this Item item, IMarked value) => true;
                }
                """,
                EmitChecks(fromReference)).Run(),
            generated);

    // Another generator does not see the code of Foam, and Foam does not see its code.
    private static RunResult AddGenerated(RunResult run, string source)
        => run with
        {
            Output = run.Output.AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(
                    "using Checks;\nusing Foam;\nnamespace App;\n" + source,
                    (CSharpParseOptions)run.Output.SyntaxTrees[0].Options,
                    "Generated.cs",
                    cancellationToken: TestContext.Current.CancellationToken))
        };

    private static MetadataReference? EmitChecks(bool fromReference)
        => fromReference ? new CompilationTest(Checks, "Checks").Run().EmitReference() : null;

    private static string Ids(RunResult result)
        => string.Join(
            ", ",
            result.GeneratorDiagnostics.Select(static issue => issue.Id).Order(StringComparer.Ordinal));

    private static IEnumerable<Diagnostic> CSharpErrors(RunResult result)
        => result.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static issue => issue.Severity == DiagnosticSeverity.Error);
}
