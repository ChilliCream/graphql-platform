using System.ComponentModel;
using System.Reflection;
using Foam.Resilience;

namespace Foam.Tests;

public sealed class HiddenSurfaceTests
{
    private const BindingFlags PublicMembers =
        BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    [Theory]
    [InlineData(typeof(StepRuntime))]
    [InlineData(typeof(Retry<,>))]
    public void GeneratedMember_Should_BeHiddenFromSuggestions_When_ItsNameHasTheFoamPrefix(Type typeInAssembly)
    {
        // arrange
        var members = FoamMembers(typeInAssembly.Assembly.GetTypes());

        // act
        var visible = members.Where(member => !IsHidden(member)).Select(Describe);

        // assert
        Assert.Empty(visible);
    }

    [Fact]
    public void GeneratedMember_Should_BeHiddenFromSuggestions_When_TheGeneratorWritesItIntoAStep()
    {
        // arrange
        var members = FoamMembers(typeof(GeneratedAsyncChain).Assembly.GetTypes());

        // act
        var visible = members.Where(member => !IsHidden(member)).Select(Describe);

        // assert
        Assert.Contains(members, member => member.DeclaringType == typeof(GeneratedAsyncChain));
        Assert.Contains(members, member => member is Type { Name: "__FoamServiceContract" });
        Assert.Empty(visible);
    }

    [Fact]
    public void StepRuntime_Should_SuggestOnlyItsConstructorsAndDefault()
    {
        // act
        var suggested = typeof(StepRuntime)
            .GetMembers(PublicMembers)
            .Where(member => member is not MethodInfo { IsSpecialName: true } && !IsHidden(member))
            .Select(member => member.Name)
            .Order(StringComparer.Ordinal);

        // assert
        Assert.Equal(
            [.. Enumerable.Repeat(ConstructorInfo.ConstructorName, 3), nameof(StepRuntime.Default)],
            suggested);
    }

    [Fact]
    public void StepContext_Should_SuggestOnlyTheMembersThatStepsCall()
    {
        // act
        var suggested = typeof(StepContext)
            .GetMembers(PublicMembers)
            .Where(member => member is not MethodInfo { IsSpecialName: true } && !IsHidden(member))
            .OrderBy(member => member.Name, StringComparer.Ordinal)
            .Select(member =>
                member is MethodInfo method ? $"{method.Name}`{method.GetGenericArguments().Length}" : member.Name
            );

        // assert
        Assert.Equal(
            ["CancellationToken", "FindScoped`1", "Get`1", "GetScoped`1", "InvokeAsync`1", "Services"],
            suggested);
    }

    [Theory]
    [InlineData(typeof(IPlan<>), "ExecuteAsync")]
    [InlineData(typeof(Result<>), "RunAsync")]
    [InlineData(typeof(Retry<,>), "Plan")]
    [InlineData(typeof(Timeout<>), "Plan")]
    [InlineData(typeof(Plan<,>), "IsRunByStepEntry")]
    [InlineData(typeof(CallContract), "LeafPlan")]
    public void Member_Should_BeHiddenFromSuggestions_When_OnlyFoamAndGeneratedCodeCallIt(Type type, string name)
    {
        // act
        var member = Assert.Single(type.GetMember(name, PublicMembers));

        // assert
        Assert.True(IsHidden(member), Describe(member));
    }

    [Theory]
    [InlineData(typeof(IStepExecutor))]
    [InlineData(typeof(StepExecutor))]
    public void TypedExecuteAsync_Should_BeHiddenFromSuggestions(Type executor)
    {
        // act
        var overload = Assert.Single(
            executor.GetMethods(PublicMembers),
            method => method.GetGenericArguments().Length == 2);

        // assert
        Assert.True(IsHidden(overload), Describe(overload));
    }

    // Private members are out: only the step's own body can see them.
    private static IEnumerable<MemberInfo> FoamMembers(IEnumerable<Type> types)
        => types
            .SelectMany(type => type.GetMembers(PublicMembers | BindingFlags.NonPublic))
            .Where(member => member.Name.StartsWith("__Foam", StringComparison.Ordinal) && !IsPrivate(member));

    private static bool IsPrivate(MemberInfo member)
        => member switch
        {
            Type type => type.IsNestedPrivate,
            MethodBase method => method.IsPrivate,
            FieldInfo field => field.IsPrivate,
            PropertyInfo property => property.GetAccessors(nonPublic: true).All(accessor => accessor.IsPrivate),
            _ => false
        };

    private static bool IsHidden(MemberInfo member)
        => member.GetCustomAttribute<EditorBrowsableAttribute>()?.State == EditorBrowsableState.Never;

    private static string Describe(MemberInfo member) => $"{member.DeclaringType}.{member.Name}";
}
