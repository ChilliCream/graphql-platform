using System.Reflection;

namespace Foam.Resilience.Tests;

public sealed class GenericParameterNamingTests
{
    [Theory]
    [InlineData(typeof(Flow))]
    [InlineData(typeof(Schedule))]
    public void PublicApi_Should_UseTPrefixedGenericParameterNames(Type assemblyAnchor)
    {
        var types = assemblyAnchor.Assembly.GetExportedTypes().Where(type => !type.IsNested).ToArray();
        var methods = types.SelectMany(type => type.GetMethods(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly));
        var parameters = types.SelectMany(type => type.GetGenericArguments()).Concat(
            methods.SelectMany(method => method.GetGenericArguments()));

        Assert.All(parameters, parameter => Assert.Matches("^T(?:[A-Z][A-Za-z0-9]*)?$", parameter.Name));
    }
}
