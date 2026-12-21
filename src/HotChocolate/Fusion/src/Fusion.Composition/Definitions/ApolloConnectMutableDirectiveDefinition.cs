using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using DirectiveLocation = HotChocolate.Types.DirectiveLocation;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The Apollo <c>@connect</c> directive declares a connector on a field or an object type of a
/// connect schema that does not declare the directive itself.
/// </summary>
internal sealed class ApolloConnectMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public ApolloConnectMutableDirectiveDefinition(
        string name,
        IInputType stringType,
        IInputType httpType,
        IInputType batchType,
        IInputType errorsType,
        IInputType selectionType,
        IInputType booleanType)
        : base(name)
    {
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Source, stringType));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Id, stringType));
        Arguments.Add(new MutableInputFieldDefinition(ArgumentNames.Http, httpType));
        Arguments.Add(new MutableInputFieldDefinition(ArgumentNames.Batch, batchType));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Errors, errorsType));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Selection,
                new NonNullType(selectionType)));
        Arguments.Add(
            new MutableInputFieldDefinition(ArgumentNames.Entity, booleanType)
            {
                DefaultValue = new BooleanValueNode(false)
            });
        Arguments.Add(
            new MutableInputFieldDefinition(WellKnownArgumentNames.IsSuccess, selectionType));
        IsRepeatable = true;
        Locations = DirectiveLocation.FieldDefinition | DirectiveLocation.Object;
    }

    private static class ArgumentNames
    {
        public const string Batch = "batch";
        public const string Entity = "entity";
        public const string Http = "http";
    }
}
