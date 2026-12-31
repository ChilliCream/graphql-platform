using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class MissingConditionEstablisherTests
{
    private const string SaveStep = """
        using Foam;
        namespace App;
        public sealed record Item;
        public sealed class Writable;
        public static partial class S
        {
            [Step] public partial record Save([Requires<Writable>] Item Item)
            {
                private Result<Item> Execute() => Flow.Ok(Item);
            }
        }
        """;

    private const string Steps = SaveStep + "\n" + """
        [Step] public partial record SaveFromPlan(Item Item)
        {
            private IStep<Item> Execute() => S.Save(Item);
        }
        [Step] public partial record Run(Item Item)
        {
            private IStep<Item> Execute() => new SaveFromPlan(Item).Then(_ => S.Save(Item));
        }
        """;

    [Fact]
    public void Report_Should_PointToPreconditionOnce_When_NoStepEstablishesTheFact()
    {
        // arrange
        var test = new CompilationTest(Steps);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM403", issue.Id);
        Assert.Equal("Condition without an establishing step", issue.Descriptor.Title.ToString());
        Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
        Assert.Equal("Requires<Writable>", Steps.Substring(issue.Location.SourceSpan.Start, issue.Location.SourceSpan.Length));
        Assert.Equal("'S.Save(Item)' requires 'Writable' on input 'Item' with value 'Item'. "
            + "No visible step establishes it on 'Item'. Add a leaf check with '[Proves<Writable>] Item Item' that fails when the check fails. "
            + "Start with '[Step] partial record CheckWritable([Proves<Writable>] Item Item)'. Compose it before 'S.Save(Item)'. "
            + "Do not declare Proves without implementing the check. See https://chillicream.com/docs/foam/diagnostics/foam403 or docs/diagnostics/foam403.md in the Foam package.", issue.GetMessage());
        Assert.Equal("", issue.Properties["foam.fix"]);
        var caller = Assert.Single(issue.AdditionalLocations);
        Assert.Equal(
            Steps.IndexOf("S.Save(Item)", StringComparison.Ordinal) + "S.Save(".Length,
            caller.SourceSpan.Start);
        Assert.Equal("Item", Steps.Substring(caller.SourceSpan.Start, caller.SourceSpan.Length));
        Assert.Equal("App.S.Save", issue.Properties["foam.step"]);
        Assert.Equal("Item", issue.Properties["foam.input"]);
        Assert.Equal("", issue.Properties["foam.candidates"]);
    }

    [Fact]
    public void Report_Should_PointToPrecondition_When_TheFactIsEstablishedOnADifferentType()
    {
        // arrange
        var test = new CompilationTest(Steps);
        test.Add("""
            using Foam;
            namespace App;
            [Step] public partial record CheckOther([Proves<Writable>] string Item)
            {
                private Result<string> Execute() => Flow.Ok(Item);
            }
            """, "Check.cs");

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM403", issue.Id);
        Assert.Equal("Steps.cs", issue.Location.GetLineSpan().Path);
        Assert.Equal("Requires<Writable>", Steps.Substring(issue.Location.SourceSpan.Start, issue.Location.SourceSpan.Length));
    }

    [Fact]
    public void Report_Should_NotSuggestDuplicatingACheck_When_ItsDeclarationIsInvalid()
    {
        // arrange
        const string check = """
            using Foam;
            namespace App;
            [Step] public record CheckWritable([Proves<Writable>] Item Item)
            {
                private Result<Item> Execute() => Flow.Ok(Item);
            }
            """;
        var test = new CompilationTest(Steps);
        test.Add(check, "Check.cs");

        // act
        var before = test.Run().GeneratorDiagnostics;
        test.Replace("Check.cs", check.Replace("public record", "public partial record", StringComparison.Ordinal));
        var after = test.Run().GeneratorDiagnostics;

        // assert
        Assert.Contains(before, issue => issue.Id == "FOAM101");
        Assert.DoesNotContain(before, issue => issue.Id == "FOAM403");
        Assert.Equal(2, after.Length);
        Assert.All(after, issue =>
        {
            Assert.Equal("FOAM401", issue.Id);
            Assert.Equal("App.CheckWritable", issue.Properties["foam.candidates"]);
        });
    }

    [Fact]
    public void Report_Should_PointToEachMissingArgument_When_ThePreconditionIsInMetadata()
    {
        // arrange
        var reference = new CompilationTest(SaveStep, "Library").Run().EmitReference(metadataOnly: true);
        const string callers = """
            using Foam;
            using App;
            namespace Consumer;
            [Step] public partial record Run(App.Item Item)
            {
                private IStep<App.Item> Execute() => App.S.Save(Item).Then(_ => App.S.Save(Item));
            }
            """;
        var test = new CompilationTest(callers, reference: reference);

        // act
        var issues = test.Run().GeneratorDiagnostics;

        // assert
        Assert.Equal(2, issues.Length);
        Assert.All(issues, issue =>
        {
            Assert.Equal("FOAM403", issue.Id);
            Assert.Equal("Item", callers.Substring(issue.Location.SourceSpan.Start, issue.Location.SourceSpan.Length));
            Assert.Empty(issue.AdditionalLocations);
        });
        Assert.NotEqual(issues[0].Location.SourceSpan, issues[1].Location.SourceSpan);
    }

    [Theory]
    [InlineData("App.Item", "FOAM401", 2)]
    [InlineData("string", "FOAM403", 1)]
    public void Report_Should_UseTheCheckInputType_When_TheCheckIsOnlyVisibleThroughAnExternAlias(
        string checkInput, string expectedId, int expectedCount)
    {
        // arrange
        var contracts = new CompilationTest("namespace App; public sealed record Item; public sealed class Writable;", "Contracts");
        var shared = contracts.Run().EmitReference(metadataOnly: true);
        var checks = new CompilationTest($$"""
            using Foam;
            namespace Checks;
            [Step] public partial record CheckWritable([Proves<App.Writable>] {{checkInput}} Item)
            {
                private Result<{{checkInput}}> Execute() => Flow.Ok(Item);
            }
            """, "Checks", shared);
        var aliasOnly = checks.Run().EmitReference(metadataOnly: true).WithAliases(["Remote"]);
        var source = Steps.Replace("public sealed record Item;\npublic sealed class Writable;\n", "");
        var test = new CompilationTest("extern alias Remote;\n" + source, reference: shared);
        test.AddReference(aliasOnly);

        // act
        var issues = test.Run().GeneratorDiagnostics;

        // assert
        Assert.Equal(expectedCount, issues.Length);
        Assert.All(issues, issue =>
        {
            Assert.Equal(expectedId, issue.Id);
            Assert.Equal("", issue.Properties["foam.candidates"]);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Report_Should_KeepTheCallSiteError_When_AnEstablisherHasItsOwnPrecondition(bool fromReference)
    {
        // arrange
        const string check = """
            using Foam;
            namespace Checks;
            public sealed class Reviewed;
            [Step] public partial record CheckWritable([Requires<Reviewed>, Proves<App.Writable>] App.Item Item)
            {
                private Result<App.Item> Execute() => Flow.Ok(Item);
            }
            """;
        var test = new CompilationTest(Steps);
        if (fromReference)
        {
            var contracts = new CompilationTest("namespace App; public sealed record Item; public sealed class Writable;", "Contracts");
            var reference = contracts.Run().EmitReference(metadataOnly: true);
            var library = new CompilationTest(check, "Checks", reference);
            var callers = Steps.Replace("public sealed record Item;\npublic sealed class Writable;\n", "");
            test.Replace("Steps.cs", callers);
            test.AddReference(reference);
            test.AddReference(library.Run().EmitReference(metadataOnly: true));
        }
        else
        {
            test.Add(check, "Check.cs");
        }

        // act
        var issues = test.Run().GeneratorDiagnostics;

        // assert
        Assert.Equal(2, issues.Length);
        Assert.All(issues, issue =>
        {
            Assert.Equal("FOAM401", issue.Id);
            Assert.Equal("Checks.CheckWritable", issue.Properties["foam.candidates"]);
        });
    }
}
