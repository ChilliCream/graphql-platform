using System.Runtime.Loader;

namespace Foam.Analyzers.Tests;

public sealed class PrivateAnswerMethodTests
{
    private const string Group = """
        using System.Collections.Immutable;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;

        namespace Shop;

        public sealed record Client(int Id);
        public sealed record Denied;

        public static partial class Clients
        {
            private sealed class Writable;

            public static bool Allows([Proves<Writable>] Client client) => client.Id > 0;

            [Step]
            public sealed partial record Update([Requires<Writable>] Client Client)
            {
                private int Execute() => Client.Id;
            }
        }

        """;

    private const string InferredCheck = """
        public static partial class Clients
        {
            [Step]
            public sealed partial record Check(Client Client)
            {
                private IStep<Unit> Execute() => Allows(Client) ? Ok() : Error(new Denied());
            }
        }

        """;

    [Fact]
    public async Task Run_Should_VerifyTheGuarantee_When_AHelperInsideTheStepProvesAPrivateCondition()
    {
        // arrange
        var test = new CompilationTest(
            Group
                + """
                public static partial class Clients
                {
                    [Step]
                    public sealed partial record Check([Ensures<Writable>] Client Client)
                    {
                        private static bool IsWritable([Proves<Writable>] Client client) => client.Id > 0;

                        private IStep<Unit> Execute() => IsWritable(Client) ? Ok() : Error(new Denied());
                    }
                }

                [Step]
                public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute()
                        => from client in Ok(new Client(Id))
                           where Clients.Check(client)
                           select Clients.Update(client);
                }
                """,
            withImplementationOutput: true);

        // act
        var value = await ExecuteAsync(test, "Shop");

        // assert
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData("from c in Ok(Client) where Allows(c) ? Ok() : Error(new Denied()) select Clients.Update(c)")]
    [InlineData("Allows(Client) ? Ok(Clients.Update(Client)) : Error(new Denied())")]
    [InlineData("Allows(Client) && Client.Id < 10 ? Ok(Clients.Update(Client)) : Error(new Denied())")]
    [InlineData("!Allows(Client) ? Error(new Denied()) : Ok(Clients.Update(Client))")]
    [InlineData(
        "ForEach(new[] { Client }, c => Allows(c) ? Ok(Clients.Update(c)) : Error(new Denied())).Map(a => a[0])")]
    [InlineData("from c in Ok(Client) where c.AllowsExtension() ? Ok() : Error(new Denied()) select Clients.Update(c)")]
    [InlineData("from c in Ok(Client) where c.AllowsBlock() ? Ok() : Error(new Denied()) select Clients.Update(c)")]
    [InlineData(
        "from c in Ok(Client) where AllowsGeneric<Writable>(c) ? Ok() : Error(new Denied()) select Clients.Update(c)")]
    public async Task Run_Should_UseTheProof_When_APlanInANestedGroupTestsTheCheckedValue(string body)
    {
        // arrange
        var test = Nested(body);

        // act
        var value = await ExecuteAsync(test, "Shop");

        // assert
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData("from c in Ok(Client) where !Allows(c) ? Ok() : Error(new Denied()) select Clients.Update(c)")]
    [InlineData("Allows(Client) ? Error(new Denied()) : Ok(Clients.Update(Client))")]
    [InlineData("Allows(Client) || Client.Id < 10 ? Ok(Clients.Update(Client)) : Error(new Denied())")]
    [InlineData("!Allows(Client) ? Ok(Clients.Update(Client)) : Error(new Denied())")]
    [InlineData(
        "ForEach(new[] { Client }, c => Allows(Client) ? Ok(Clients.Update(c)) : Error(new Denied())).Map(a => a[0])")]
    [InlineData(
        "from c in Ok(Client) where !c.AllowsExtension() ? Ok() : Error(new Denied()) select Clients.Update(c)")]
    [InlineData("from c in Ok(Client) where !c.AllowsBlock() ? Ok() : Error(new Denied()) select Clients.Update(c)")]
    [InlineData(
        "from c in Ok(Client) where !AllowsGeneric<Writable>(c) ? Ok() : Error(new Denied()) select Clients.Update(c)")]
    [InlineData("from c in Ok(Client) where Allows(Other) ? Ok() : Error(new Denied()) select Clients.Update(c)")]
    [InlineData("Allows(Other) ? Ok(Clients.Update(Client)) : Error(new Denied())")]
    [InlineData("Allows(Other) && Client.Id < 10 ? Ok(Clients.Update(Client)) : Error(new Denied())")]
    [InlineData("!Allows(Other) ? Error(new Denied()) : Ok(Clients.Update(Client))")]
    [InlineData(
        "from c in Ok(Client) where Other.AllowsExtension() ? Ok() : Error(new Denied()) select Clients.Update(c)")]
    [InlineData("from c in Ok(Client) where Other.AllowsBlock() ? Ok() : Error(new Denied()) select Clients.Update(c)")]
    public void Generate_Should_RequireTheCondition_When_TheCallDoesNotProveTheValueOnThatBranch(string body)
    {
        // arrange
        var test = Nested(body);

        // act
        var run = test.Run();

        // assert
        Assert.Contains(Assert.Single(run.GeneratorDiagnostics).Id, new[] { "FOAM401", "FOAM403" });
    }

    [Theory]
    [InlineData("Clients.Allows(c)")]
    [InlineData("c.AllowsExtension()")]
    [InlineData("c.AllowsBlock()")]
    public void Generate_Should_DropTheProof_When_TheCallerCannotNameTheCondition(string call)
    {
        // arrange
        var test = new CompilationTest(
            Group
                + Operators
                + $$"""
                [Step]
                public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute()
                        => from c in Ok(new Client(Id))
                           where {{call}} ? Ok() : Error(new Denied())
                           select Clients.Update(c);
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Contains(Assert.Single(run.GeneratorDiagnostics).Id, new[] { "FOAM401", "FOAM403" });
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static diagnostic => diagnostic.Id == "CS0122");
    }

    [Fact]
    public async Task Run_Should_UseTheInferredGuarantee_When_ACompositionCallsTheCheckInTheGroup()
    {
        // arrange
        var test = new CompilationTest(
            Group
                + InferredCheck
                + """
                public static partial class Clients
                {
                    [Step]
                    public sealed partial record CheckedUpdate(Client Client)
                    {
                        private IStep<int> Execute()
                            => Clients.Check(Client).Then(_ => Clients.Update(Client));
                    }
                }

                [Step]
                public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => Ok(new Client(Id)).Then(client => Clients.CheckedUpdate(client));
                }
                """,
            withImplementationOutput: true);

        // act
        var value = await ExecuteAsync(test, "Shop");

        // assert
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_UseTheInferredGuarantee_When_AnotherProjectCallsTheCheck(bool metadata)
    {
        // arrange
        var library = new CompilationTest(
            Group + InferredCheck,
            name: "ShopLibrary",
            withImplementationOutput: true).Run();
        library.AssertValid();
        var test = new CompilationTest(
            """
            using System.Threading.Tasks;
            using Foam;
            using Shop;
            using static Foam.Flow;

            namespace App;

            [Step]
            public sealed partial record Run(int Id)
            {
                private IStep<int> Execute()
                    => from c in Ok(new Client(Id))
                       where Clients.Check(c)
                       select Clients.Update(c);
            }
            """,
            reference: metadata ? library.EmitReference(metadataOnly: true) : library.Output.ToMetadataReference(),
            withImplementationOutput: true);

        // act
        var value = await ExecuteAsync(test, "App", library);

        // assert
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData("Clients.Tag(Client).Then(_ => Clients.Update(Client))")]
    [InlineData("Clients.ReturnTagged(Client).Then(c => Clients.Update(c))")]
    [InlineData(
        "from yes in Clients.Test(Client) where yes ? Ok() : Error(new Denied()) select Clients.Update(Client)")]
    [InlineData("Clients.TagAs<Writable>(Client).Then(_ => Clients.Update(Client))")]
    [InlineData("new Clients.TagAs<Writable>(Client).Then(_ => Clients.Update(Client))")]
    [InlineData("Clients.ReturnTaggedAs<Writable>(Client).Then(c => Clients.Update(c))")]
    [InlineData(
        "from yes in Clients.TestAs<Writable>(Client) where yes ? Ok() : Error(new Denied()) select Clients.Update(Client)")]
    [InlineData(
        "from c in Ok(Client) let witness = new Writable() where Clients.TagFrom(witness, c) select Clients.Update(c)")]
    public async Task Run_Should_CarryThePrivateFact_When_AGroupedStepProvesIt(string body)
    {
        // arrange
        var test = Nested(body, LeafChecks);

        // act
        var value = await ExecuteAsync(test, "Shop");

        // assert
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData(false, false, "Tests.Tag<Writable, Client>(Client)")]
    [InlineData(true, false, "Tests.Tag<Writable, Client>(Client)")]
    [InlineData(false, true, "Tests.ReturnTagged<Writable, Client>(Client)")]
    [InlineData(true, true, "Tests.ReturnTagged<Writable, Client>(Client)")]
    [InlineData(
        false,
        false,
        "from yes in Tests.Check<Writable, Client>(Client) where yes ? Ok() : Error(new Denied()) select new Unit()")]
    [InlineData(
        true,
        false,
        "from yes in Tests.Check<Writable, Client>(Client) where yes ? Ok() : Error(new Denied()) select new Unit()")]
    public async Task Run_Should_CloseThePrivateCondition_When_AReferencedGenericStepTakesIt(
        bool metadata,
        bool provesResult,
        string check)
    {
        // arrange
        var library = new CompilationTest(
            """
            using Foam;

            namespace GenericChecks;

            public static partial class Tests
            {
                [Step]
                public sealed partial record Tag<TCondition, TValue>([Proves(nameof(TCondition))] TValue Value)
                {
                    private void Execute() { }
                }

                [Step]
                public sealed partial record ReturnTagged<TCondition, TValue>(TValue Value)
                {
                    [return: Proves(nameof(TCondition))]
                    private TValue Execute() => Value;
                }

                [Step]
                public sealed partial record Check<TCondition, TValue>([Proves(nameof(TCondition), When = true)] TValue Value)
                {
                    private bool Execute() => true;
                }
            }
            """,
            name: "SharedChecks",
            withImplementationOutput: true).Run();
        library.AssertValid();
        var test = new CompilationTest(
            "using GenericChecks;\n"
                + Group
                + $$"""
                public static partial class Clients
                {
                    [Step]
                    public sealed partial record CheckFromLibrary(Client Client)
                    {
                        private IStep<{{(provesResult ? "Client" : "Unit")}}> Execute() => {{check}};
                    }

                    [Step]
                    public sealed partial record CheckedUpdate(Client Client)
                    {
                        private IStep<int> Execute()
                            => Clients.CheckFromLibrary(Client).Then({{(
                    provesResult ? "client => Clients.Update(client)" : "_ => Clients.Update(Client)")}});
                    }
                }

                [Step]
                public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => Ok(new Client(Id)).Then(client => Clients.CheckedUpdate(client));
                }
                """,
            reference: metadata ? library.EmitReference(metadataOnly: true) : library.Output.ToMetadataReference(),
            withImplementationOutput: true);

        // act
        var value = await ExecuteAsync(test, "Shop", library);

        // assert
        Assert.Equal(7, value);
    }

    private const string LeafChecks = """
        public static partial class Clients
        {
            [Step] public sealed partial record Tag([Proves<Writable>] Client Client)
            {
                private void Execute() { }
            }

            [Step] public sealed partial record ReturnTagged(Client Client)
            {
                [return: Proves<Writable>] private Client Execute() => Client;
            }

            [Step] public sealed partial record Test([Proves<Writable>(When = true)] Client Client)
            {
                private bool Execute() => Client.Id > 0;
            }

            [Step] public sealed partial record TagAs<TCondition>([Proves(nameof(TCondition))] Client Client)
            {
                private void Execute() { }
            }

            [Step] public sealed partial record TagFrom<TCondition>(
                TCondition Witness, [Proves(nameof(TCondition))] Client Client)
            {
                private void Execute() { }
            }

            [Step] public sealed partial record ReturnTaggedAs<TCondition>(Client Client)
            {
                [return: Proves(nameof(TCondition))] private Client Execute() => Client;
            }

            [Step] public sealed partial record TestAs<TCondition>([Proves(nameof(TCondition), When = true)] Client Client)
            {
                private bool Execute() => Client.Id > 0;
            }
        }

        """;

    private const string Operators = """
        public static partial class Clients
        {
            public static bool AllowsExtension([Proves<Writable>] this Client client) => client.Id > 0;

            extension([Proves<Writable>] Client client)
            {
                public bool AllowsBlock() => client.Id > 0;
            }

            public static bool AllowsGeneric<TCondition>([Proves(nameof(TCondition))] Client client) => client.Id > 0;
        }

        """;

    private static CompilationTest Nested(string body, string declarations = "")
        => new(
            Group
                + Operators
                + declarations
                + $$"""
                public static partial class Clients
                {
                    public static partial class Writes
                    {
                        [Step]
                        public sealed partial record Request(Client Client, Client Other)
                        {
                            private IStep<int> Execute() => {{body}};
                        }
                    }
                }

                [Step]
                public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute()
                        => from client in Ok(new Client(Id))
                           from other in Ok(new Client(Id + 1))
                           select Clients.Writes.Request(client, other);
                }
                """,
            withImplementationOutput: true);

    private static async Task<int> ExecuteAsync(CompilationTest test, string ns, RunResult? library = null)
    {
        test.Add(
            $$"""
            using System.Threading.Tasks;
            using Foam;

            namespace {{ns}};

            public static class Probe
            {
                public static async Task<int> ExecuteAsync()
                    => (await new StepExecutor().ExecuteAsync(new Run(7))).Value;
            }
            """,
            "Probe.cs");
        var result = test.Run();
        result.AssertValid();
        Assert.Empty(await result.AnalyzeAsync());
        var context = new AssemblyLoadContext(nameof(PrivateAnswerMethodTests), isCollectible: true);
        try
        {
            if (library is not null)
            {
                Load(context, library);
            }

            var probe = Load(context, result).GetType(ns + ".Probe", throwOnError: true)!;
            return await (Task<int>)probe.GetMethod("ExecuteAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static System.Reflection.Assembly Load(AssemblyLoadContext context, RunResult run)
    {
        using var stream = new MemoryStream();
        var emitted = run.Output.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        stream.Position = 0;
        return context.LoadFromStream(stream);
    }
}
