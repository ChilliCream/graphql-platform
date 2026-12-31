using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

public sealed class FixSuggestionTests
{
    [Theory]
    [InlineData("CheckBefore", "Read().Do(p => Check(p)).Then(p => Save(p))", "from p in Read() where Check(p) from saved in Save(p) select saved")]
    [InlineData("KeepValue", "Read().Then(p => Save(p))", "from p in Read() from saved in Save(p) select saved")]
    [InlineData("RetypeHandler", "Read().OrElse(error => error switch { Missing => Restore(), _ => error })", "(from p in Read() select p).OrElse(error => error switch { Missing => Restore(), _ => error })")]
    [InlineData("WrapInProvide", "Flow.Provide(Read(), db)", "Flow.Provide(from p in Read() select p, db)")]
    [InlineData("KeepContinuation", "Read().Then(p => Save(p))", "(from p in Read() select p).Then(p => Save(p))")]
    [InlineData("AddUsingStatic", "using static App.SExtensions;", "using static App.SExtensions;")]
    public void Render_Should_ProduceValidSyntax_When_EachStyleIsRequested(string kind, string fluent, string query)
    {
        // arrange
        const string querySource = "from p in Read() select p";
        var styles = new[]
        {
            (CompositionStyle.Fluent, "Read()", fluent),
            (CompositionStyle.Query, querySource, query)
        };

        foreach (var (style, source, expected) in styles)
        {
            FixSuggestion fix = kind switch
            {
                "CheckBefore" => new FixSuggestion.CheckBefore("Read()", "p", "Check(p)", "Save(p)", "saved"),
                "KeepValue" => new FixSuggestion.KeepValue("Read()", "p", "Save(p)", "saved"),
                "RetypeHandler" => new FixSuggestion.RetypeHandler(style == CompositionStyle.Query ? source : "Read()", "Missing", "error", "Restore()"),
                "WrapInProvide" => new FixSuggestion.WrapInProvide(source, "db"),
                "KeepContinuation" => new FixSuggestion.KeepContinuation(style == CompositionStyle.Query ? source : "Read()", "p => Save(p)"),
                _ => new FixSuggestion.AddUsingStatic("App.SExtensions")
            };

            // act
            var code = fix.Render(style);

            // assert
            Assert.Equal(expected, code);
            var file = kind == "AddUsingStatic" ? code : $"class C {{ object Execute() => {code}; }}";
            var token = TestContext.Current.CancellationToken;
            Assert.Empty(CSharpSyntaxTree.ParseText(file, cancellationToken: token).GetDiagnostics(token));
        }
    }
}
