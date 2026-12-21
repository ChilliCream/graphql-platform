using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The Apollo <c>@source</c> directive declares a named HTTP source of a connect schema that does
/// not declare the directive itself.
/// </summary>
internal sealed class ApolloSourceMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public ApolloSourceMutableDirectiveDefinition(
        string name,
        IInputType stringType,
        IInputType httpType,
        IInputType errorsType,
        IInputType selectionType)
        : base(name)
    {
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Name,
                new NonNullType(stringType)));
        Arguments.Add(
            new MutableInputFieldDefinition(ArgumentNames.Http, new NonNullType(httpType)));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Errors, errorsType));
        Arguments.Add(
            new MutableInputFieldDefinition(WellKnownArgumentNames.IsSuccess, selectionType));
        IsRepeatable = true;
        Locations = DirectiveLocation.Schema;
    }

    private static class ArgumentNames
    {
        public const string Http = "http";
    }
}
