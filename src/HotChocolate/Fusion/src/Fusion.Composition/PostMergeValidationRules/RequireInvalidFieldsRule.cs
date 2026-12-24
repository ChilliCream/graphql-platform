using HotChocolate.Fusion.Events;
using HotChocolate.Fusion.Events.Contracts;
using HotChocolate.Fusion.Extensions;
using HotChocolate.Fusion.Info;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Rewriters;
using HotChocolate.Fusion.Validators;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Logging.LogEntryHelper;
using static HotChocolate.Fusion.Properties.CompositionResources;
using static HotChocolate.Fusion.WellKnownArgumentNames;
using static HotChocolate.Fusion.WellKnownDirectiveNames;

namespace HotChocolate.Fusion.PostMergeValidationRules;

/// <summary>
/// Validates that the selection map of <c>@require(field: "…")</c> selects existing fields of the
/// composed schema and that every field path of the selection map contains a field that the source
/// schema declaring the requirement does not serve, reporting a <c>REQUIRE_INVALID_FIELDS</c> error
/// otherwise. A context path is validated against the types that set the context in the declaring
/// source schema and is not part of the path check.
/// </summary>
/// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Require-Invalid-Fields">
/// Specification
/// </seealso>
internal sealed class RequireInvalidFieldsRule : IEventHandler<SchemaEvent>
{
    public void Handle(SchemaEvent @event, CompositionContext context)
    {
        var schema = @event.Schema;

        var sourceArgumentGroup = context.SchemaDefinitions
            .SelectMany(s => s.Types.OfType<MutableObjectTypeDefinition>(), (s, o) => (s, o))
            .SelectMany(x => x.o.Fields.AsEnumerable(), (x, f) => (x.s, x.o, f))
            .SelectMany(
                x => x.f.Arguments.AsEnumerable().Where(a => a.HasRequireDirective),
                (x, a) => new FieldArgumentInfo(a, x.f, x.o, x.s))
            .Where(info =>
                schema.Types.ContainsName(info.Argument.Type.AsTypeDefinition().Name)
                && schema.Types.ContainsName(info.Type.Name));

        var validator = new FieldSelectionMapValidator(
            schema,
            disallowNullableFieldsOnPathToNonNullInputType: true);

        foreach (var (sourceArgument, _, sourceType, sourceSchema) in sourceArgumentGroup)
        {
            var requireDirective = sourceArgument.Directives[Require].First();
            var fieldArgumentValue = (string)requireDirective.Arguments[Field].Value!;
            var fieldSelectionMapParser = new FieldSelectionMapParser(fieldArgumentValue);
            var fieldSelectionMap = fieldSelectionMapParser.Parse();
            var inputTypeNode = sourceArgument.Type.ToTypeNode();
            var inputTypeDefinition = schema.Types[sourceArgument.Type.AsTypeDefinition().Name];
            var inputType = inputTypeNode.RewriteToType(inputTypeDefinition);
            var outputTypeNode = sourceType.ToTypeNode();
            var outputTypeDefinition = schema.Types[sourceType.Name];
            var outputType = outputTypeNode.RewriteToType(outputTypeDefinition);
            var contextTypes = sourceArgument.GetContextTypes(sourceSchema, schema);
            var errors = validator.Validate(fieldSelectionMap, inputType, outputType, contextTypes);

            // Every field path of the selection map must contain a field that the requiring schema
            // does not serve.
            if (outputTypeDefinition is MutableComplexTypeDefinition complexType)
            {
                var requiringSchemaName = StringUtilities.ToConstantCase(sourceSchema.Name);
                var selectionSet =
                    ValueSelectionToSelectionSetRewriter.Rewrite([fieldSelectionMap]);
                var servedPaths = new List<string>();

                CollectServedPaths(
                    selectionSet,
                    complexType,
                    complexType.Name,
                    hasFieldAbove: false,
                    allServed: true,
                    schema,
                    requiringSchemaName,
                    servedPaths);

                foreach (var servedPath in servedPaths)
                {
                    errors =
                        errors.Add(
                            string.Format(
                                RequireInvalidFieldsRule_RequiredPathServedByRequiringSchema,
                                servedPath,
                                sourceSchema.Name));
                }
            }

            if (errors.Any())
            {
                context.Log.Write(
                    RequireInvalidFields(
                        requireDirective,
                        sourceArgument,
                        sourceSchema,
                        errors));
            }
        }
    }

    /// <summary>
    /// Adds the distinct field paths of <paramref name="selectionSet"/>, selected on
    /// <paramref name="type"/> below <paramref name="path"/>, on which the requiring schema serves
    /// every field to <paramref name="servedPaths"/>, in selection order. A <c>__typename</c> leaf
    /// comes from the schema that resolved the field above it.
    /// </summary>
    private static void CollectServedPaths(
        SelectionSetNode selectionSet,
        ITypeDefinition type,
        string path,
        bool hasFieldAbove,
        bool allServed,
        MutableSchemaDefinition schema,
        string requiringSchemaName,
        List<string> servedPaths)
    {
        foreach (var selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode fieldNode
                    when type is MutableComplexTypeDefinition complexType
                        && complexType.Fields.TryGetField(fieldNode.Name.Value, out var field):
                    var fieldPath = $"{path}.{field.Name}";
                    var fieldServed =
                        allServed
                        && IsServedOnPath(complexType, field, schema, requiringSchemaName);

                    if (fieldNode.SelectionSet is not null)
                    {
                        CollectServedPaths(
                            fieldNode.SelectionSet,
                            field.Type.AsTypeDefinition(),
                            fieldPath,
                            hasFieldAbove: true,
                            fieldServed,
                            schema,
                            requiringSchemaName,
                            servedPaths);
                    }
                    else if (fieldServed && !servedPaths.Contains(fieldPath))
                    {
                        servedPaths.Add(fieldPath);
                    }

                    break;

                case FieldNode { Name.Value: WellKnownFieldNames.TypeName }
                    when hasFieldAbove && allServed:
                    var typeNamePath = $"{path}.{WellKnownFieldNames.TypeName}";

                    if (!servedPaths.Contains(typeNamePath))
                    {
                        servedPaths.Add(typeNamePath);
                    }

                    break;

                case InlineFragmentNode inlineFragment:
                    var typeInScope =
                        inlineFragment.TypeCondition is { } typeCondition
                        && schema.Types.TryGetType(typeCondition.Name.Value, out var conditionType)
                            ? conditionType
                            : type;

                    CollectServedPaths(
                        inlineFragment.SelectionSet,
                        typeInScope,
                        path,
                        hasFieldAbove,
                        allServed,
                        schema,
                        requiringSchemaName,
                        servedPaths);
                    break;
            }
        }
    }

    /// <summary>
    /// Determines whether the requiring schema serves <paramref name="field"/> of
    /// <paramref name="type"/>. A field of an interface is not served when an object type that
    /// implements the interface declares the field as external in the requiring schema.
    /// </summary>
    private static bool IsServedOnPath(
        MutableComplexTypeDefinition type,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema,
        string requiringSchemaName)
    {
        if (!IsServedBy(field, requiringSchemaName))
        {
            return false;
        }

        if (type is not MutableInterfaceTypeDefinition)
        {
            return true;
        }

        foreach (var possibleType in schema.GetPossibleTypes(type))
        {
            if (possibleType.Fields.TryGetField(field.Name, out var implementingField)
                && implementingField.IsPartial(requiringSchemaName))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Determines whether the source schema contributes the merged field without declaring it
    /// external, either as a partial field or as an external key field it only echoes.
    /// </summary>
    private static bool IsServedBy(MutableOutputFieldDefinition field, string schemaName)
    {
        var fusionFieldDirective =
            field.Directives.AsEnumerable().FirstOrDefault(
                d => d.Name == FusionField && (string)d.Arguments[Schema].Value! == schemaName);

        if (fusionFieldDirective is null)
        {
            return false;
        }

        var isPartial =
            fusionFieldDirective.Arguments.TryGetValue(Partial, out var partial)
            && (bool)partial.Value!;
        var isSourceExternal =
            fusionFieldDirective.Arguments.TryGetValue(SourceExternal, out var sourceExternal)
            && (bool)sourceExternal.Value!;

        return !isPartial && !isSourceExternal;
    }
}
