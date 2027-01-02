using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// C# takes two types that it does not know for unrelated ones. A pattern that tests for a type and reads a member that
/// C# does not know then seems to match nothing, although it can match.
/// </summary>
public sealed partial class WrittenPatternTypeTests
{
    public static MatrixTheoryData<string, bool> UnknownMembers
        => new(
            [
                "Get.Base() is Late { N: int x } ? Num(x) : Num(0)",
                "Get.Base() is Late { N: int x } t ? Num(x) : Num(0)",
                "Get.Base() is Late { N: int x } t ? Take(\"\" + x + t) : Take(0)",
                "Get.Base() is Late { N: int x } t ? Text(Get.Pick(t) + x) : Num(0)",
                "Get.Base() is Late { N: int x, Name: string y } ? Text(y + x) : Num(0)",
                "Get.Base() is Late(Late a, int b) ? Take(\"\" + a + b) : Take(0)",
                "Get.One() is LateBase t and Late u ? Take(\"\" + t + u) : Take(0)",
                "(Get.Base(), Id) is (Late { N: int x }, _) ? Num(x) : Num(0)",
                "Get.Hidden() is Late { N: int x } ? Num(x) : Num(0)",
                "Get.Base() is not Late { N: int x } ? Num(0) : Num(x)",
                "Get.Base() is not (not Late { N: int x }) ? Num(x) : Num(0)",
                "!(Get.Base() is Late { N: int x }) || Id > 3 ? Num(0) : Num(x)",
                "Get.Base() is Late { N: int x } && Id > 1 ? Num(x) : Num(0)",
                "Id switch { > 1 when Get.Base() is Late { N: int x } => Num(x), _ => Num(1) }",
                "Get.Base() switch { Late { N: int x } => Num(x), _ => Num(0) }",
                // The pattern names a known type, but C# does not know its base.
                "Get.Heir() is Heir { N: int x } ? Num(x) : Num(0)",
                "Get.Heir() is Heir { N: int x } t ? Num(x + t.Own) : Num(0)",
                "Get.Heir() is not Heir { N: int x } ? Num(0) : Num(x)",
                "Get.Heir() is Heir { N: int x } && Id > 1 ? Num(x) : Num(0)",
                "!(Get.Heir() is Heir { N: int x }) ? Num(0) : Num(x)",
                "Get.Heir() is IHeir { Size: int x } ? Num(x) : Num(0)",
                "Id switch { > 1 when Get.Heir() is Heir { N: int x } t => Num(x + t.Own), _ => Num(1) }",
                // C# does not know the value of a step of the project either.
                "GetShape(Id).Then(s => s is { Size: int x } and Circle ? Take(x) : Take(0))",
                "GetShape(Id).Then(s => s is { Size: int x } and Circle c ? Take(x + c.Radius) : Take(0))",
                // C# reads the variable nowhere that it can reach.
                "Get.Base() is Late v ? Num(0) : Id > 0 && false ? TakeLate(v) : Num(1)",
                "Get.Base() is Late { N: int v } ? Num(0) : Id > 0 && false ? Num(v) : Num(1)",
                "Get.Base() is not Late { N: int v } ? Id > 0 && false ? Num(v) : Num(1) : Num(v)",
                "Get.Base() is not Late { N: int v } ? (Id > 0 && false ? Num(v) : Num(1)) : Num(v)"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(UnknownMembers))]
    public Task Run_Should_GiveTheValueOfCSharp_When_APatternReadsAnUnknownMember(string body, bool isReferenced)
        => AssertSameAsync(body, isReferenced);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Run_Should_GiveTheValueOfCSharp_When_ThePatternNamesAnUnknownConstant(bool isReferenced)
        => AssertSameAsync(
            "Limit is LateNumbers.Three and var x ? Num(x) : Num(0)",
            isReferenced,
            // The authored pattern always matches, which is what this row is about.
            allowed: "CS8793");

    public static MatrixTheoryData<string, bool> OpenOutcomes
        => new(
            [
                "Get.Base() is Late { N: 3 } ? Text(Name) : Num(1)",
                "Get.Base() is not Late { N: 3 } ? Num(1) : Text(Name)",
                "Get.Heir() is Heir { N: 3 } ? Text(Name) : Num(1)",
                "Get.Base() is Late { N: 3 } && Id > 0 ? Text(Name) : Num(1)",
                "Id > 9 || Get.Base() is Late { N: 3 } ? Text(Name) : Num(1)",
                "!(Get.Base() is Late { N: 3 }) ? Num(1) : Text(Name)",
                "Id switch { > 1 when Get.Base() is Late { N: 3 } => Text(Name), _ => Num(1) }",
                "Id switch { > 1 when Get.Heir() is Heir { N: 3 } => Text(Name), _ => Num(1) }",
                "Id switch { var n when Get.Base() is not Late { N: 3 } => Num(n), _ => Text(Name) }",
                "Get.Base() switch { Late { N: 3 } => Text(Name), _ => Num(1) }",
                "Limit switch { LateNumbers.Three => Text(Name), _ => Num(1) }",
                "Limit switch { LateNumbers.Three or 9 => Text(Name), _ => Num(1) }"
            ],
            [false, true]);

    // A copy that Foam takes for one that never runs has no null warning.
    [Theory]
    [MemberData(nameof(OpenOutcomes))]
    public async Task Generate_Should_KeepTheNullWarning_When_ThePatternCanMatch(string body, bool isReferenced)
    {
        // act
        var (output, run, library) = Run(body, isReferenced);

        // assert
        Assert.Empty(run.Diagnostics);
        var warnings = output
            .GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
            .ToArray();
        Assert.Equal(["CS8604", "CS8604"], warnings.Select(static warning => warning.Id));
        Assert.Single(warnings, static warning => warning.Location.GetMappedLineSpan().HasMappedPath);
        foreach (var id in new[] { 2, 5 })
        {
            await AuthoredResult.AssertSameAsync<string>(output, library, "App.Caller", id);
        }
    }
}
