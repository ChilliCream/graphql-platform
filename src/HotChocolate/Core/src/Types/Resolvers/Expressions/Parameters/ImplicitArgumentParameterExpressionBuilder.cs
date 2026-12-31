using System.Reflection;

namespace HotChocolate.Resolvers.Expressions.Parameters;

internal sealed class ImplicitArgumentParameterExpressionBuilder
    : ArgumentParameterExpressionBuilder
{
    public override bool CanHandle(ParameterInfo parameter)
        => true;
}
