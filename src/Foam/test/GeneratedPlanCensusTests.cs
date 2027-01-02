using System.Reflection;

namespace Foam;

public sealed class GeneratedPlanCensusTests
{
    [Fact]
    public void Generate_Should_AttachCompiledMethods_When_CompositionsAreSupported()
    {
        // arrange
        var assembly = typeof(GeneratedPlanCensusTests).Assembly;

        // act
        var missing = assembly.GetTypes().Where(IsGeneratedComposition)
            .Where(type => !GetRoot(type).HasCompiledMethod)
            .Select(type => type.FullName);

        // assert
        Assert.Empty(missing);
    }

    private static bool IsGeneratedComposition(Type type)
    {
        if (!type.IsDefined(typeof(StepAttribute), inherit: false)
            || type.GetProperty("__FoamSharedPlan") is null
            || type.GetMethod(
                "Execute",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                is not { } execute)
        {
            return false;
        }
        var result = execute.ReturnType;
        return result.GetInterfaces().Append(result).Any(static contract => contract.IsGenericType
            && contract.GetGenericTypeDefinition() == typeof(IStep<>));
    }

    private static PlanNode GetRoot(Type type)
    {
        if (type.ContainsGenericParameters)
        {
            var arguments = type.GetGenericArguments()
                .Select(static parameter => parameter.GetGenericParameterConstraints().FirstOrDefault() ?? typeof(int))
                .ToArray();
            type = type.MakeGenericType(arguments);
        }
        return Assert.IsType<PlanNode>(type.GetProperty("__FoamSharedPlan")!.GetValue(null), exactMatch: false);
    }
}
