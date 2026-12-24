using System.Collections.Immutable;
using HotChocolate.Fusion.ApolloConnect.Mapping;
using HotChocolate.Fusion.Connectors;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Properties.CompositionResources;
using ValidationLogEntry = HotChocolate.Logging.LogEntry;
using ValidationLogEntryCodes = HotChocolate.Logging.LogEntryCodes;

namespace HotChocolate.Fusion.Logging;

internal static class LogEntryHelper
{
    public static LogEntry AuthenticatedMismatch(
        SchemaCoordinate coordinate,
        MutableSchemaDefinition schema,
        IEnumerable<string> markedSchemaNames,
        IEnumerable<string> unmarkedSchemaNames)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_AuthenticatedMismatch,
                coordinate,
                FormatSchemaNames(markedSchemaNames),
                FormatSchemaNames(unmarkedSchemaNames))
            .SetCode(LogEntryCodes.AuthenticatedMismatch)
            .SetSeverity(LogSeverity.Warning)
            .SetCoordinate(coordinate)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_AuthenticatedMismatch_Resolution,
                coordinate,
                FormatSchemaNames(unmarkedSchemaNames))
            .Build();
    }

    public static LogEntry PolicyDirectiveArgumentInvalid(
        string directiveName,
        string argumentName,
        IValueNode? value,
        SchemaCoordinate coordinate,
        MutableSchemaDefinition schema)
    {
        var builder = LogEntryBuilder.New();

        if (value is null)
        {
            builder.SetMessage(
                LogEntryHelper_PolicyDirectiveArgumentMissing,
                directiveName,
                argumentName,
                coordinate,
                schema.Name);
        }
        else
        {
            builder.SetMessage(
                LogEntryHelper_PolicyDirectiveArgumentInvalid,
                directiveName,
                argumentName,
                coordinate,
                schema.Name,
                value);
        }

        return builder
            .SetCode(LogEntryCodes.PolicyDirectiveArgumentInvalid)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_PolicyDirectiveArgumentInvalid_Resolution,
                argumentName)
            .Build();
    }

    public static LogEntry PolicyGroupCountExceeded(
        string requirement,
        SchemaCoordinate coordinate,
        MutableSchemaDefinition schema,
        int groupCount,
        int threshold)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_PolicyGroupCountExceeded,
                requirement,
                coordinate,
                groupCount,
                threshold)
            .SetCode(LogEntryCodes.PolicyGroupCountExceeded)
            .SetSeverity(LogSeverity.Warning)
            .SetCoordinate(coordinate)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_PolicyGroupCountExceeded_Resolution,
                requirement,
                coordinate)
            .Build();
    }

    public static LogEntry PolicyInherited(
        SchemaCoordinate coordinate,
        ImmutableArray<string> paths,
        ImmutableArray<string> schemaNames)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_PolicyInherited,
                coordinate,
                string.Join("; ", paths.Select(static p => $"'{p}'")),
                FormatSchemaNames(schemaNames))
            .SetCode(LogEntryCodes.PolicyInherited)
            .SetSeverity(LogSeverity.Warning)
            .SetCoordinate(coordinate)
            .SetResolution(
                LogEntryHelper_PolicyInherited_Resolution,
                coordinate,
                FormatSchemaNames(schemaNames))
            .Build();
    }

    public static LogEntry PolicyOnInterfaceObject(
        MutableObjectTypeDefinition standIn,
        string directiveName,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_PolicyOnInterfaceObject,
                standIn.Name,
                schema.Name,
                directiveName)
            .SetCode(LogEntryCodes.PolicyOnInterfaceObject)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(standIn)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_PolicyOnInterfaceObject_Resolution,
                directiveName,
                standIn.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry PolicyTransitiveRequirementsMissing(
        SchemaCoordinate requiringCoordinate,
        SchemaCoordinate dependencyCoordinate,
        SchemaCoordinate viaCoordinate,
        MutableSchemaDefinition schema,
        IEnumerable<string> uncoveredDirectiveNames)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_PolicyTransitiveRequirementsMissing,
                requiringCoordinate,
                dependencyCoordinate,
                viaCoordinate,
                schema.Name,
                string.Join(", ", uncoveredDirectiveNames.Select(static n => $"'@{n}'")))
            .SetCode(LogEntryCodes.PolicyTransitiveRequirementsMissing)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(requiringCoordinate)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_PolicyTransitiveRequirementsMissing_Resolution,
                requiringCoordinate,
                schema.Name,
                dependencyCoordinate)
            .Build();
    }

    private static string FormatSchemaNames(IEnumerable<string> schemaNames)
        => string.Join(", ", schemaNames.Select(static n => $"'{n}'"));

    private static string TypesNotMergeableResolution(
        string format,
        SchemaCoordinate coordinate,
        MutableSchemaDefinition schemaA,
        IType type,
        MutableSchemaDefinition schemaB,
        IType otherType)
    {
        var typeText = type.ToTypeNode().ToString(indented: false);
        var otherTypeText = otherType.ToTypeNode().ToString(indented: false);
        var namedType = type.NamedType();
        var otherNamedType = otherType.NamedType();

        if (typeText == otherTypeText && namedType.Kind != otherNamedType.Kind)
        {
            return string.Format(
                LogEntryHelper_TypesNotMergeable_KindResolution,
                coordinate,
                typeText,
                namedType.Name,
                schemaA.Name,
                namedType.Kind,
                schemaB.Name,
                otherNamedType.Kind);
        }

        return string.Format(
            format,
            coordinate,
            schemaA.Name,
            typeText,
            schemaB.Name,
            otherTypeText);
    }

    public static LogEntry BatchArgumentNotList(
        MutableOutputFieldDefinition field,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_BatchArgumentNotList, type.Name, field.Name, schema.Name)
            .SetCode(LogEntryCodes.BatchArgumentNotList)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(new SchemaCoordinate(type.Name, field.Name))
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry BatchLookupMissing(
        MutableOutputFieldDefinition field,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_BatchLookupMissing, type.Name, field.Name, schema.Name)
            .SetCode(LogEntryCodes.BatchLookupMissing)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(new SchemaCoordinate(type.Name, field.Name))
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry BatchMaxSizeInvalid(
        MutableOutputFieldDefinition field,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema,
        bool isNonPositive)
    {
        var coordinate = new SchemaCoordinate(type.Name, field.Name);
        var builder = LogEntryBuilder.New();

        if (isNonPositive)
        {
            builder.SetMessage(LogEntryHelper_BatchMaxSizeInvalid, type.Name, field.Name, schema.Name);
        }
        else
        {
            builder.SetMessage(
                LogEntryHelper_ConnectInvalidArgument,
                WellKnownArgumentNames.MaxSize,
                WellKnownDirectiveNames.Batch,
                coordinate,
                schema.Name);
        }

        return builder
            .SetCode(LogEntryCodes.BatchMaxSizeInvalid)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry BatchNotInConnectorSchema(
        MutableOutputFieldDefinition field,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_BatchNotInConnectorSchema, type.Name, field.Name, schema.Name)
            .SetCode(LogEntryCodes.BatchNotInConnectorSchema)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(new SchemaCoordinate(type.Name, field.Name))
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry BatchResultNotList(
        MutableOutputFieldDefinition field,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_BatchResultNotList, type.Name, field.Name, schema.Name)
            .SetCode(LogEntryCodes.BatchResultNotList)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(new SchemaCoordinate(type.Name, field.Name))
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectAuthoredBatchNotSupported(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidConnector,
            LogEntryHelper_ConnectAuthoredBatchNotSupported,
            coordinate,
            schema);

    public static LogEntry ConnectBatchKeyRequired(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidConnector,
            LogEntryHelper_ConnectBatchKeyRequired,
            coordinate,
            schema);

    public static LogEntry ConnectConflictingRequestVariables(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidConnector,
            LogEntryHelper_ConnectConflictingRequestVariables,
            coordinate,
            schema);

    public static LogEntry ConnectContextImportNotSupported(MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidConnector,
            LogEntryHelper_ConnectContextImportNotSupported,
            null,
            schema,
            schema.Name);

    public static LogEntry ConnectDuplicateId(
        string id,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidId,
            LogEntryHelper_ConnectDuplicateId,
            coordinate,
            schema,
            id,
            schema.Name);

    public static LogEntry ConnectInvalidArgument(
        string name,
        string directiveName,
        string location,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ConnectInvalidArgument,
                name,
                directiveName,
                location,
                schema.Name)
            .SetCode(LogEntryCodes.ConnectInvalidArgument)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectInvalidBatchKey(
        string key,
        string typeName,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidConnector,
            LogEntryHelper_ConnectInvalidBatchKey,
            coordinate,
            schema,
            key,
            typeName);

    public static LogEntry ConnectInvalidBatchLocation(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidConnector,
            LogEntryHelper_ConnectInvalidBatchLocation,
            coordinate,
            schema);

    public static LogEntry ConnectInvalidHttpMethod(
        string directiveName,
        string location,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ConnectInvalidHttpMethod,
                directiveName,
                location,
                schema.Name)
            .SetCode(LogEntryCodes.ConnectInvalidHttpMethod)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectInvalidId(
        string id,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidId,
            LogEntryHelper_ConnectInvalidId,
            coordinate,
            schema,
            id);

    public static LogEntry ConnectInvalidLocation(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidConnector,
            LogEntryHelper_ConnectInvalidLocation,
            coordinate,
            schema);

    public static LogEntry ConnectInvalidMapping(
        ApolloMappingSyntaxException error,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidMapping,
            LogEntryHelper_ConnectInvalidMapping,
            coordinate,
            schema,
            error.Message,
            error.Line,
            error.Column);

    public static LogEntry ConnectInvalidParentPath(
        string path,
        string typeName,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidConnector,
            LogEntryHelper_ConnectInvalidParentPath,
            coordinate,
            schema,
            path,
            typeName);

    public static LogEntry ConnectInvalidTypeKind(
        ITypeDefinition type,
        TypeKind expectedKind,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidConnector,
            LogEntryHelper_ConnectInvalidTypeKind,
            type.Coordinate,
            schema,
            type.Name,
            schema.Name,
            expectedKind,
            type.Kind);

    public static LogEntry ConnectInvalidTypeLevelConnector(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidConnector,
            LogEntryHelper_ConnectInvalidTypeLevelConnector,
            coordinate,
            schema);

    public static LogEntry ConnectRequiresNotFederationRequires(
        string requiresName,
        SchemaCoordinate coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidConnector,
            LogEntryHelper_ConnectRequiresNotFederationRequires,
            coordinate,
            schema,
            coordinate,
            schema.Name,
            requiresName);

    public static LogEntry ConnectRouterContextCollision(
        string fieldName,
        string existingOwner,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectRouterContextCollision,
            LogEntryHelper_ConnectRouterContextCollision,
            null,
            schema,
            fieldName,
            schema.Name,
            existingOwner);

    public static LogEntry ConnectSelectionRequired(
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
        => CreateConnectError(
            LogEntryCodes.ConnectInvalidConnector,
            LogEntryHelper_ConnectSelectionRequired,
            coordinate,
            schema);

    public static LogEntry ConnectUnknownArgument(
        string name,
        string directiveName,
        string location,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ConnectUnknownArgument,
                name,
                directiveName,
                location,
                schema.Name)
            .SetCode(LogEntryCodes.ConnectUnknownArgument)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectVersionNotSupported(
        string version,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ConnectVersionNotSupported, version, schema.Name)
            .SetCode(LogEntryCodes.ConnectVersionNotSupported)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .Build();
    }

    private static LogEntry CreateConnectError(
        string code,
        string messageFormat,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema,
        params object[] args)
        => LogEntryBuilder.New()
            .SetMessage(messageFormat, args)
            .SetCode(code)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetSchema(schema)
            .Build();

    public static LogEntry ConnectorBatchArgumentsInvalid(
        MutableOutputFieldDefinition field,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ConnectorBatchArgumentsInvalid,
                type.Name,
                field.Name,
                schema.Name)
            .SetCode(LogEntryCodes.ConnectorBatchArgumentsInvalid)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(new SchemaCoordinate(type.Name, field.Name))
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorBatchKeyMissing(
        MutableInputFieldDefinition argument,
        MutableOutputFieldDefinition field,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ConnectorBatchKeyMissing,
                type.Name,
                field.Name,
                schema.Name,
                argument.Name)
            .SetCode(LogEntryCodes.ConnectorBatchKeyMissing)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(new SchemaCoordinate(type.Name, field.Name, argument.Name))
            .SetTypeSystemMember(argument)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorDirectiveRedefined(
        string directiveName,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ConnectorDirectiveRedefined,
                schema.Name,
                directiveName)
            .SetCode(LogEntryCodes.ConnectorDirectiveRedefined)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorParentKeyMissing(
        MutableOutputFieldDefinition field,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ConnectorParentKeyMissing, type.Name, field.Name, schema.Name)
            .SetCode(LogEntryCodes.ConnectorParentKeyMissing)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(new SchemaCoordinate(type.Name, field.Name))
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorTypeNameReserved(
        ITypeDefinition type,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ConnectorTypeNameReserved,
                type.Name,
                schema.Name)
            .SetCode(LogEntryCodes.ConnectorTypeNameReserved)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(type)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorSchemaNameConflict(
        string generatedSchemaName,
        ConnectorOriginMetadata origin,
        string existingSchemaName)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ConnectorSchemaNameConflict,
                generatedSchemaName,
                origin.TypeName,
                origin.FieldName,
                origin.SchemaName,
                existingSchemaName)
            .SetCode(LogEntryCodes.ConflictingSourceSchemaName)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(new SchemaCoordinate(origin.TypeName, origin.FieldName))
            .Build();
    }

    public static LogEntry ConnectorSourceDuplicated(string sourceName, MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ConnectorSourceDuplicated, sourceName, schema.Name)
            .SetCode(LogEntryCodes.ConnectorSourceDuplicated)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorSourceNamesSchema(
        string sourceName,
        MutableSchemaDefinition schema,
        MutableSchemaDefinition namedSchema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ConnectorSourceNamesSchema,
                sourceName,
                schema.Name,
                namedSchema.Name)
            .SetCode(LogEntryCodes.ConnectorSourceNameConflict)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorSourceDeclaredInOtherSchema(
        string sourceName,
        MutableSchemaDefinition schema,
        MutableSchemaDefinition otherSchema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ConnectorSourceDeclaredInOtherSchema,
                sourceName,
                schema.Name,
                otherSchema.Name)
            .SetCode(LogEntryCodes.ConnectorSourceNameConflict)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorSourceUnknown(
        Directive directive,
        MutableOutputFieldDefinition field,
        string sourceName,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ConnectorSourceUnknown, field.Coordinate.ToString(), schema.Name, sourceName)
            .SetCode(LogEntryCodes.ConnectorSourceUnknown)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(field.Coordinate)
            .SetTypeSystemMember(directive)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorRouteNotAbsolute(
        Directive directive,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ConnectorRouteNotAbsolute, field.Coordinate.ToString(), schema.Name)
            .SetCode(LogEntryCodes.ConnectorRouteNotAbsolute)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(field.Coordinate)
            .SetTypeSystemMember(directive)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorHeaderInvalid(
        Directive directive,
        string headerName,
        string location,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ConnectorHeaderInvalid, headerName, location, schema.Name)
            .SetCode(LogEntryCodes.ConnectorHeaderInvalid)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(directive)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorFunctionNameReserved(
        Directive directive,
        string functionName,
        string mapping,
        string? headerName,
        string location,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
    {
        var builder = LogEntryBuilder.New();

        if (headerName is null)
        {
            builder.SetMessage(
                LogEntryHelper_ConnectorFunctionNameReserved,
                functionName,
                mapping,
                location,
                schema.Name);
        }
        else
        {
            builder.SetMessage(
                LogEntryHelper_ConnectorFunctionNameReservedInHeader,
                functionName,
                mapping,
                headerName,
                location,
                schema.Name);
        }

        return builder
            .SetCode(LogEntryCodes.ConnectorFunctionNameReserved)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(directive)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorFieldNotProvided(
        MutableObjectTypeDefinition type,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ConnectorFieldNotProvided, type.Name, field.Name, schema.Name)
            .SetCode(LogEntryCodes.ConnectorFieldNotProvided)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(field.Coordinate)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorSubscriptionNotSupported(MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ConnectorSubscriptionNotSupported, schema.Name)
            .SetCode(LogEntryCodes.ConnectorSubscriptionNotSupported)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorSelectionProvidesFieldWithArguments(
        Directive directive,
        MutableOutputFieldDefinition field,
        MutableOutputFieldDefinition providedField,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ConnectorSelectionProvidesFieldWithArguments,
                field.Coordinate.ToString(),
                schema.Name,
                providedField.Coordinate.ToString())
            .SetCode(LogEntryCodes.ConnectorSelectionProvidesFieldWithArguments)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(field.Coordinate)
            .SetTypeSystemMember(directive)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorOverrideFromConnectorSchema(
        Directive overrideDirective,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema,
        string connectorSchemaName)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ConnectorOverrideFromConnectorSchema,
                field.Coordinate.ToString(),
                schema.Name,
                connectorSchemaName)
            .SetCode(LogEntryCodes.ConnectorOverrideFromConnectorSchema)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(field.Coordinate)
            .SetTypeSystemMember(overrideDirective)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ConnectorDirectiveMisplaced(
        Directive directive,
        string location,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ConnectorDirectiveMisplaced, directive.Name, location, schema.Name)
            .SetCode(LogEntryCodes.ConnectorDirectiveMisplaced)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(directive)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ContextNameInvalid(
        Directive contextDirective,
        ITypeDefinition type,
        string name,
        MutableSchemaDefinition schema)
    {
        var coordinate = new SchemaCoordinate(type.Name);

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ContextNameInvalid, type.Name, schema.Name, name)
            .SetCode(LogEntryCodes.ContextNameInvalid)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(contextDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ContextNameInvalid_Resolution,
                type.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry ContextNameReserved(
        Directive contextDirective,
        ITypeDefinition type,
        string name,
        MutableSchemaDefinition schema)
    {
        var coordinate = new SchemaCoordinate(type.Name);

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ContextNameReserved, type.Name, schema.Name, name)
            .SetCode(LogEntryCodes.ContextNameReserved)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(contextDirective)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry ContextOnInterfaceObject(
        Directive contextDirective,
        MutableObjectTypeDefinition standIn,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ContextOnInterfaceObject, standIn.Name, schema.Name)
            .SetCode(LogEntryCodes.ContextOnInterfaceObject)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(standIn.Coordinate)
            .SetTypeSystemMember(contextDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ContextOnInterfaceObject_Resolution,
                standIn.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry DisallowedInaccessibleBuiltInScalar(
        MutableScalarTypeDefinition scalar,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_DisallowedInaccessibleBuiltInScalar,
                scalar.Name,
                schema.Name)
            .SetCode(LogEntryCodes.DisallowedInaccessible)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(scalar)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_DisallowedInaccessible_Resolution,
                scalar.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry DisallowedInaccessibleIntrospectionType(
        ITypeDefinition type,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_DisallowedInaccessibleIntrospectionType,
                type.Name,
                schema.Name)
            .SetCode(LogEntryCodes.DisallowedInaccessible)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(type)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_DisallowedInaccessible_Resolution,
                type.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry DisallowedInaccessibleIntrospectionField(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_DisallowedInaccessibleIntrospectionField,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.DisallowedInaccessible)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_DisallowedInaccessible_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry DisallowedInaccessibleIntrospectionArgument(
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_DisallowedInaccessibleIntrospectionArgument,
                argument.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.DisallowedInaccessible)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(argument)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_DisallowedInaccessible_Resolution,
                argument.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry DisallowedInaccessibleDirectiveArgument(
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_DisallowedInaccessibleDirectiveArgument,
                argument.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.DisallowedInaccessible)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(argument)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_DisallowedInaccessible_Resolution,
                argument.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry EmptyMergedEnumType(
        MutableEnumTypeDefinition enumType,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_EmptyMergedEnumType, enumType.Name)
            .SetCode(LogEntryCodes.EmptyMergedEnumType)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(enumType)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EmptyMergedEnumType_Resolution,
                enumType.Name)
            .Build();
    }

    public static LogEntry EmptyMergedInputObjectType(
        MutableInputObjectTypeDefinition inputObjectType,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_EmptyMergedInputObjectType, inputObjectType.Name)
            .SetCode(LogEntryCodes.EmptyMergedInputObjectType)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(inputObjectType)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EmptyMergedInputObjectType_Resolution,
                inputObjectType.Name)
            .Build();
    }

    public static LogEntry EmptyMergedInterfaceType(
        MutableInterfaceTypeDefinition interfaceType,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_EmptyMergedInterfaceType, interfaceType.Name)
            .SetCode(LogEntryCodes.EmptyMergedInterfaceType)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(interfaceType)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EmptyMergedInterfaceType_Resolution,
                interfaceType.Name)
            .Build();
    }

    public static LogEntry EmptyMergedObjectType(
        MutableObjectTypeDefinition objectType,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_EmptyMergedObjectType, objectType.Name)
            .SetCode(LogEntryCodes.EmptyMergedObjectType)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(objectType)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EmptyMergedObjectType_Resolution,
                objectType.Name)
            .Build();
    }

    public static LogEntry EmptyMergedUnionType(
        MutableUnionTypeDefinition unionType,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_EmptyMergedUnionType, unionType.Name)
            .SetCode(LogEntryCodes.EmptyMergedUnionType)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(unionType)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EmptyMergedUnionType_Resolution,
                unionType.Name)
            .Build();
    }

    public static LogEntry EventCursorArgumentNotString(
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_EventCursorArgumentNotString,
                argument.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.CursorArgumentNotString)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(argument)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EventCursorArgumentNotString_Resolution,
                argument.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry EventCursorArgumentRequiresCursorField(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_EventCursorArgumentRequiresCursorField,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.CursorArgumentRequiresCursorField)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EventCursorArgumentRequiresCursorField_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry EventCursorFieldNotString(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_EventCursorFieldNotString,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.CursorFieldNotString)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EventCursorFieldNotString_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry EventCursorMarkerOnNonSubscriptionField(
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_EventCursorMarkerOnNonSubscriptionField,
                argument.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.CursorMarkerOnNonSubscriptionField)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(argument)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EventCursorMarkerOnNonSubscriptionField_Resolution,
                argument.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry EventCursorMarkerOnNonSubscriptionField(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_EventCursorMarkerOnNonSubscriptionField,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.CursorMarkerOnNonSubscriptionField)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EventCursorMarkerOnNonSubscriptionField_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry EnumTypeDefaultValueInaccessible(
        MutableInputFieldDefinition inputField,
        SchemaCoordinate inaccessibleCoordinate,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_EnumTypeDefaultValueInaccessible,
                inputField.Coordinate.ToString(),
                inaccessibleCoordinate.ToString())
            .SetCode(LogEntryCodes.EnumTypeDefaultValueInaccessible)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(inputField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EnumTypeDefaultValueInaccessible_Resolution,
                inputField.Coordinate,
                inaccessibleCoordinate)
            .Build();
    }

    public static LogEntry EnumValuesMismatch(
        MutableEnumTypeDefinition enumType,
        string enumValue,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_EnumValuesMismatch,
                enumType.Name,
                schema.Name,
                enumValue)
            .SetCode(LogEntryCodes.EnumValuesMismatch)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(enumType)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EnumValuesMismatch_Resolution,
                enumValue,
                enumType.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry ExternalArgumentDefaultMismatch(
        IValueNode? externalDefaultValue,
        MutableInputFieldDefinition externalArgument,
        MutableSchemaDefinition externalSchema,
        IValueNode? defaultValue,
        string schemaName)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ExternalArgumentDefaultMismatch,
                externalDefaultValue is null ? "(null)" : externalDefaultValue.ToString(),
                externalArgument.Coordinate.ToString(),
                externalSchema.Name,
                defaultValue is null ? "(null)" : defaultValue.ToString(),
                schemaName)
            .SetCode(LogEntryCodes.ExternalArgumentDefaultMismatch)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(externalArgument)
            .SetSchema(externalSchema)
            .SetResolution(
                LogEntryHelper_ExternalArgumentDefaultMismatch_Resolution,
                externalArgument.Coordinate,
                externalSchema.Name,
                schemaName)
            .Build();
    }

    public static LogEntry ExternalArgumentMissing(
        MutableOutputFieldDefinition externalField,
        MutableSchemaDefinition schema,
        string argumentName)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ExternalArgumentMissing,
                externalField.Coordinate.ToString(),
                schema.Name,
                argumentName)
            .SetCode(LogEntryCodes.ExternalArgumentMissing)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(externalField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ExternalArgumentMissing_Resolution,
                argumentName,
                externalField.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ExternalArgumentTypeMismatch(
        MutableInputFieldDefinition externalArgument,
        SchemaCoordinate externalFieldCoordinate,
        MutableSchemaDefinition externalSchema,
        string otherSchemaName,
        IInputType otherArgumentType)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ExternalArgumentTypeMismatch,
                externalArgument.Name,
                externalFieldCoordinate.ToString(),
                externalSchema.Name,
                externalArgument.Type.ToTypeNode().ToString(indented: false),
                otherSchemaName,
                otherArgumentType.ToTypeNode().ToString(indented: false))
            .SetCode(LogEntryCodes.ExternalArgumentTypeMismatch)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(externalArgument)
            .SetSchema(externalSchema)
            .SetResolution(
                LogEntryHelper_ExternalArgumentTypeMismatch_Resolution,
                externalArgument.Name,
                externalFieldCoordinate,
                externalSchema.Name,
                otherArgumentType.ToTypeNode().ToString(indented: false),
                otherSchemaName)
            .Build();
    }

    public static LogEntry ExternalMissingOnBase(
        MutableOutputFieldDefinition externalField,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ExternalMissingOnBase,
                externalField.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.ExternalMissingOnBase)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(externalField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ExternalMissingOnBase_Resolution,
                externalField.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ExternalOnInterface(
        MutableOutputFieldDefinition externalField,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ExternalOnInterface,
                externalField.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.ExternalOnInterface)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(externalField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ExternalOnInterface_Resolution,
                externalField.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ExternalOverrideCollision(
        MutableOutputFieldDefinition externalField,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ExternalOverrideCollision,
                externalField.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.ExternalOverrideCollision)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(externalField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ExternalOverrideCollision_Resolution,
                externalField.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ExternalProvidesCollision(
        MutableOutputFieldDefinition externalField,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ExternalProvidesCollision,
                externalField.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.ExternalProvidesCollision)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(externalField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ExternalProvidesCollision_Resolution,
                externalField.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ExternalRequireCollision(
        MutableOutputFieldDefinition externalField,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ExternalRequireCollision,
                externalField.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.ExternalRequireCollision)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(externalField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ExternalRequireCollision_Resolution,
                externalField.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ExternalTypeMismatch(
        MutableOutputFieldDefinition externalField,
        MutableSchemaDefinition externalSchema,
        string otherSchemaName,
        IOutputType otherFieldType)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ExternalTypeMismatch,
                externalField.Coordinate.ToString(),
                externalSchema.Name,
                externalField.Type.ToTypeNode().ToString(indented: false),
                otherSchemaName,
                otherFieldType.ToTypeNode().ToString(indented: false))
            .SetCode(LogEntryCodes.ExternalTypeMismatch)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(externalField)
            .SetSchema(externalSchema)
            .SetResolution(
                LogEntryHelper_ExternalTypeMismatch_Resolution,
                externalField.Coordinate,
                externalSchema.Name,
                otherFieldType.ToTypeNode().ToString(indented: false),
                otherSchemaName)
            .Build();
    }

    public static LogEntry ExternalUnused(
        MutableOutputFieldDefinition externalField,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ExternalUnused,
                externalField.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.ExternalUnused)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(externalField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ExternalUnused_Resolution,
                externalField.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry FieldArgumentTypesNotMergeable(
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schemaA,
        MutableInputFieldDefinition otherArgument,
        MutableSchemaDefinition schemaB)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_FieldArgumentTypesNotMergeable,
                argument.Coordinate.ToString(),
                schemaA.Name,
                schemaB.Name)
            .SetCode(LogEntryCodes.FieldArgumentTypesNotMergeable)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(argument)
            .SetSchema(schemaA)
            .SetResolution(
                TypesNotMergeableResolution(
                    LogEntryHelper_FieldArgumentTypesNotMergeable_Resolution,
                    argument.Coordinate,
                    schemaA,
                    argument.Type,
                    schemaB,
                    otherArgument.Type))
            .Build();
    }

    public static LogEntry FieldArgumentNotShared(
        string argumentName,
        MutableOutputFieldDefinition field,
        string typeName,
        MutableSchemaDefinition schema)
    {
        var coordinate = new SchemaCoordinate(typeName, field.Name, argumentName);

        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_FieldArgumentNotShared,
                coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.FieldArgumentNotShared)
            .SetSeverity(LogSeverity.Warning)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_FieldArgumentNotShared_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry FieldWithMissingRequiredArgument(
        string requiredArgumentName,
        MutableOutputFieldDefinition field,
        string typeName,
        MutableSchemaDefinition schema)
    {
        var coordinate = new SchemaCoordinate(typeName, field.Name, requiredArgumentName);

        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_FieldWithMissingRequiredArgument,
                coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.FieldWithMissingRequiredArgument)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_FieldWithMissingRequiredArgument_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ImplementedByInaccessible(
        MutableOutputFieldDefinition field,
        MutableOutputFieldDefinition interfaceField,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ImplementedByInaccessible,
                field.Coordinate.ToString(),
                interfaceField.Coordinate.ToString())
            .SetCode(LogEntryCodes.ImplementedByInaccessible)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ImplementedByInaccessible_Resolution,
                field.Coordinate,
                interfaceField.Coordinate)
            .Build();
    }

    public static LogEntry InputFieldDefaultMismatch(
        IValueNode defaultValueA,
        IValueNode defaultValueB,
        MutableInputFieldDefinition field,
        MutableSchemaDefinition schemaA,
        MutableSchemaDefinition schemaB)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InputFieldDefaultMismatch,
                defaultValueA,
                field.Coordinate.ToString(),
                schemaA.Name,
                defaultValueB,
                schemaB.Name)
            .SetCode(LogEntryCodes.InputFieldDefaultMismatch)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schemaA)
            .SetResolution(
                LogEntryHelper_InputFieldDefaultMismatch_Resolution,
                field.Coordinate,
                schemaA.Name,
                schemaB.Name)
            .Build();
    }

    public static LogEntry InputFieldNotShared(
        string fieldName,
        MutableInputObjectTypeDefinition inputType,
        MutableSchemaDefinition schema)
    {
        var coordinate = new SchemaCoordinate(inputType.Name, fieldName);

        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InputFieldNotShared,
                coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.InputFieldNotShared)
            .SetSeverity(LogSeverity.Warning)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(inputType)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_InputFieldNotShared_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry InputFieldTypesNotMergeable(
        MutableInputFieldDefinition field,
        MutableSchemaDefinition schemaA,
        MutableInputFieldDefinition otherField,
        MutableSchemaDefinition schemaB)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InputFieldTypesNotMergeable,
                field.Coordinate.ToString(),
                schemaA.Name,
                schemaB.Name)
            .SetCode(LogEntryCodes.InputFieldTypesNotMergeable)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schemaA)
            .SetResolution(
                TypesNotMergeableResolution(
                    LogEntryHelper_InputFieldTypesNotMergeable_Resolution,
                    field.Coordinate,
                    schemaA,
                    field.Type,
                    schemaB,
                    otherField.Type))
            .Build();
    }

    public static LogEntry InputWithMissingRequiredFields(
        string requiredFieldName,
        MutableInputObjectTypeDefinition inputType,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InputWithMissingRequiredFields,
                inputType.Name,
                schema.Name,
                requiredFieldName)
            .SetCode(LogEntryCodes.InputWithMissingRequiredFields)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(inputType)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_InputWithMissingRequiredFields_Resolution,
                requiredFieldName,
                inputType.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry InputWithMissingOneOf(
        MutableInputObjectTypeDefinition inputType,
        MutableSchemaDefinition schema,
        MutableSchemaDefinition schemaWhereOneOfIsDefined)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InputWithMissingOneOf,
                inputType.Name,
                schema.Name,
                schemaWhereOneOfIsDefined.Name)
            .SetCode(LogEntryCodes.InputWithMissingOneOf)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(inputType)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_InputWithMissingOneOf_Resolution,
                inputType.Name,
                schema.Name,
                schemaWhereOneOfIsDefined.Name)
            .Build();
    }

    public static LogEntry InterfaceFieldNoImplementation(
        MutableObjectTypeDefinition objectType,
        string fieldName,
        string interfaceName,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InterfaceFieldNoImplementation,
                objectType.Name,
                fieldName,
                interfaceName)
            .SetCode(LogEntryCodes.InterfaceFieldNoImplementation)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(objectType)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_InterfaceFieldNoImplementation_Resolution,
                fieldName,
                objectType.Name,
                interfaceName)
            .Build();
    }

    public static LogEntry InterfaceObjectFieldRequiresImplement(
        string interfaceName,
        string fieldName,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InterfaceObjectFieldRequiresImplement,
                fieldName,
                schema.Name,
                interfaceName)
            .SetCode(LogEntryCodes.InterfaceObjectFieldRequiresImplement)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_InterfaceObjectFieldRequiresImplement_Resolution,
                fieldName,
                schema.Name)
            .Build();
    }

    public static LogEntry ImplementWithoutDefault(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ImplementWithoutDefault,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.ImplementWithoutDefault)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ImplementWithoutDefault_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry InvalidProjectedFieldSharing(
        string typeName,
        string fieldName,
        string interfaceNames,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InvalidProjectedFieldSharing,
                fieldName,
                typeName,
                interfaceNames)
            .SetCode(LogEntryCodes.InvalidProjectedFieldSharing)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_InvalidProjectedFieldSharing_Resolution,
                fieldName)
            .Build();
    }

    public static LogEntry InterfaceObjectKeyMismatch(
        MutableObjectTypeDefinition standIn,
        string keyFields,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InterfaceObjectKeyMismatch,
                standIn.Name,
                schema.Name,
                keyFields)
            .SetCode(LogEntryCodes.InterfaceObjectKeyMismatch)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(standIn)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_InterfaceObjectKeyMismatch_Resolution,
                standIn.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry InterfaceObjectKeyMissing(
        MutableObjectTypeDefinition standIn,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InterfaceObjectKeyMissing,
                standIn.Name,
                schema.Name)
            .SetCode(LogEntryCodes.InterfaceObjectKeyMissing)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(standIn)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_InterfaceObjectKeyMissing_Resolution,
                standIn.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry InterfaceObjectNoInterface(
        string typeName,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InterfaceObjectNoInterface,
                typeName)
            .SetCode(LogEntryCodes.InterfaceObjectNoInterface)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_InterfaceObjectNoInterface_Resolution,
                typeName)
            .Build();
    }

    /// <summary>
    /// Creates a composition error for a negative default list size, with no associated schema member.
    /// </summary>
    public static LogEntry InvalidDefaultListSizeSettingRange(int value)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_InvalidDefaultListSizeSettingRange, value)
            .SetCode(LogEntryCodes.InvalidDefaultListSizeSetting)
            .SetSeverity(LogSeverity.Error)
            .SetResolution(LogEntryHelper_InvalidDefaultListSizeSetting_Resolution)
            .Build();
    }

    /// <summary>
    /// Creates a composition error for a default list-size literal outside the supported Int32 range,
    /// with no associated schema member.
    /// </summary>
    public static LogEntry InvalidDefaultListSizeSettingRange(string rawValue)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_InvalidDefaultListSizeSettingRange, rawValue)
            .SetCode(LogEntryCodes.InvalidDefaultListSizeSetting)
            .SetSeverity(LogSeverity.Error)
            .SetResolution(LogEntryHelper_InvalidDefaultListSizeSetting_Resolution)
            .Build();
    }

    /// <summary>
    /// Creates a composition error for a non-integer default list-size setting,
    /// with no associated schema member.
    /// </summary>
    public static LogEntry InvalidDefaultListSizeSettingType(string rawValue)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_InvalidDefaultListSizeSettingType, rawValue)
            .SetCode(LogEntryCodes.InvalidDefaultListSizeSetting)
            .SetSeverity(LogSeverity.Error)
            .SetResolution(LogEntryHelper_InvalidDefaultListSizeSetting_Resolution)
            .Build();
    }

    /// <summary>
    /// Creates a composition error for a non-positive cost-plan cache size, with no associated schema member.
    /// </summary>
    public static LogEntry InvalidCostPlanCacheSizeSetting(string rawValue)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_InvalidCostPlanCacheSizeSetting, rawValue)
            .SetCode(LogEntryCodes.InvalidCostPlanCacheSizeSetting)
            .SetSeverity(LogSeverity.Error)
            .SetResolution(LogEntryHelper_InvalidCostPlanCacheSizeSetting_Resolution)
            .Build();
    }

    /// <summary>
    /// Creates a composition error for an invalid maximum field cost, with no associated schema member.
    /// </summary>
    public static LogEntry InvalidMaxFieldCostSetting(string rawValue)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_InvalidMaxFieldCostSetting, rawValue)
            .SetCode(LogEntryCodes.InvalidMaxFieldCostSetting)
            .SetSeverity(LogSeverity.Error)
            .SetResolution(LogEntryHelper_InvalidMaxFieldCostSetting_Resolution)
            .Build();
    }

    /// <summary>
    /// Creates a composition error for an invalid maximum response size, with no associated schema member.
    /// </summary>
    public static LogEntry InvalidMaxResponseSizeSetting(string rawValue)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_InvalidMaxResponseSizeSetting, rawValue)
            .SetCode(LogEntryCodes.InvalidMaxResponseSizeSetting)
            .SetSeverity(LogSeverity.Error)
            .SetResolution(LogEntryHelper_InvalidMaxResponseSizeSetting_Resolution)
            .Build();
    }

    /// <summary>
    /// Creates a composition error for an invalid maximum type cost, with no associated schema member.
    /// </summary>
    public static LogEntry InvalidMaxTypeCostSetting(string rawValue)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_InvalidMaxTypeCostSetting, rawValue)
            .SetCode(LogEntryCodes.InvalidMaxTypeCostSetting)
            .SetSeverity(LogSeverity.Error)
            .SetResolution(LogEntryHelper_InvalidMaxTypeCostSetting_Resolution)
            .Build();
    }

    public static LogEntry InvalidFieldSharing(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema,
        ImmutableArray<string> otherSchemaNames)
    {
        var builder = LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InvalidFieldSharing,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.InvalidFieldSharing)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema);

        return (otherSchemaNames.Length == 1
            ? builder.SetResolution(
                LogEntryHelper_InvalidFieldSharing_Resolution,
                field.Coordinate.ToString(),
                schema.Name,
                otherSchemaNames[0])
            : builder.SetResolution(
                LogEntryHelper_InvalidFieldSharing_ResolutionMany,
                field.Coordinate.ToString(),
                schema.Name,
                FormatSchemaNames(otherSchemaNames)))
            .Build();
    }

    public static LogEntry InvalidGraphQL(
        string exceptionMessage,
        MutableSchemaDefinition schema,
        bool inExtensions = false)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                inExtensions
                    ? LogEntryHelper_InvalidGraphQLInExtensions
                    : LogEntryHelper_InvalidGraphQL,
                exceptionMessage)
            .SetCode(LogEntryCodes.InvalidGraphQL)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .SetResolution(
                inExtensions
                    ? LogEntryHelper_InvalidGraphQLInExtensions_Resolution
                    : LogEntryHelper_InvalidGraphQL_Resolution,
                schema.Name)
            .Build();
    }

    public static LogEntry InvalidListSizeArgumentNegativeValue(
        string argumentName,
        IValueNode value,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InvalidListSizeArgumentNegativeValue,
                argumentName,
                field.Coordinate.ToString(),
                schema.Name,
                value.ToString())
            .SetCode(LogEntryCodes.InvalidGraphQL)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_InvalidListSizeArgumentNegativeValue_Resolution,
                argumentName,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry InvalidListSizeArgumentType(
        string argumentName,
        IValueNode value,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InvalidListSizeArgumentType,
                argumentName,
                field.Coordinate.ToString(),
                schema.Name,
                value.ToString())
            .SetCode(LogEntryCodes.InvalidGraphQL)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_InvalidListSizeArgumentType_Resolution,
                argumentName,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry InvalidMergedGraphQL(
        ValidationLogEntry validationLogEntry,
        MutableSchemaDefinition schema)
    {
        const string specifiedBy =
            "https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Merged-GraphQL";

        var builder = LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_InvalidMergedGraphQL, validationLogEntry.Message)
            .SetCode(LogEntryCodes.InvalidMergedGraphQL)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(validationLogEntry.Coordinate)
            .SetTypeSystemMember(validationLogEntry.TypeSystemMember)
            .SetSchema(schema)
            .SetExtensions(
                ImmutableDictionary<string, object?>.Empty
                    .Add(
                        "schemaValidation",
                        validationLogEntry.Extensions.SetItem("code", validationLogEntry.Code))
                    .Add("specifiedBy", specifiedBy));

        var resolution = GetInvalidMergedGraphQLResolution(validationLogEntry.Code);

        if (resolution is not null && validationLogEntry.Coordinate is { } coordinate)
        {
            builder.SetResolution(resolution, coordinate.ToString());
        }
        else
        {
            builder.SetResolution(LogEntryHelper_InvalidMergedGraphQL_Resolution);
        }

        return builder.Build();
    }

    private static string? GetInvalidMergedGraphQLResolution(string validationCode)
    {
        return validationCode switch
        {
            ValidationLogEntryCodes.InputObjectUnbreakableCycle
                => LogEntryHelper_InvalidMergedGraphQL_Resolution_UnbreakableCycle,
            ValidationLogEntryCodes.InputObjectDefaultValueCycle
                => LogEntryHelper_InvalidMergedGraphQL_Resolution_DefaultValueCycle,
            ValidationLogEntryCodes.IncompatibleArgumentDefaultValue
                or ValidationLogEntryCodes.IncompatibleInputFieldDefaultValue
                => LogEntryHelper_InvalidMergedGraphQL_Resolution_DefaultValue,
            ValidationLogEntryCodes.InvalidArgumentDeprecation
                or ValidationLogEntryCodes.InvalidInputFieldDeprecation
                => LogEntryHelper_InvalidMergedGraphQL_Resolution_Deprecation,
            _ => null
        };
    }

    public static LogEntry InvalidShareableUsage(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_InvalidShareableUsage,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.InvalidShareableUsage)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_InvalidShareableUsage_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry MultipleEventStreamSources(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_MultipleEventStreamSources,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.MultipleEventStreamSources)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_MultipleEventStreamSources_Resolution,
                field.Coordinate)
            .Build();
    }

    public static LogEntry MultipleCursorArguments(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_MultipleCursorArguments,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.MultipleCursorArguments)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_MultipleCursorArguments_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry EventStreamTopicsEmpty(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_EventStreamTopicsEmpty,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.EventStreamTopicsEmpty)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EventStreamTopicsEmpty_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry EventStreamMessageAbstractTypeRequiresTypeName(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_EventStreamMessageAbstractTypeRequiresTypeName,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.EventStreamMessageAbstractTypeRequiresTypeName)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_EventStreamMessageAbstractTypeRequiresTypeName_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry MultipleCursorFields(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_MultipleCursorFields,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.MultipleCursorFields)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_MultipleCursorFields_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry IsFieldsHasContextPath(
        Directive isDirective,
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schema)
    {
        var coordinate = argument.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_IsFieldsHasContextPath, coordinate.ToString(), schema.Name)
            .SetCode(LogEntryCodes.IsFieldsHasContextPath)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(isDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_IsFieldsHasContextPath_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry IsInvalidFields(
        Directive isDirective,
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition sourceSchema,
        ImmutableArray<string> errors)
    {
        var coordinate = argument.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_IsInvalidFields, coordinate.ToString(), sourceSchema.Name)
            .SetCode(LogEntryCodes.IsInvalidFields)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(isDirective)
            .SetSchema(sourceSchema)
            .SetExtension("errors", errors)
            .SetExtensionsFormatter(ErrorFormatter)
            .SetResolution(
                LogEntryHelper_IsInvalidFields_Resolution,
                coordinate,
                sourceSchema.Name)
            .Build();
    }

    public static LogEntry IsInvalidFieldType(
        Directive isDirective,
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schema)
    {
        var coordinate = argument.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_IsInvalidFieldType, coordinate.ToString(), schema.Name)
            .SetCode(LogEntryCodes.IsInvalidFieldType)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(isDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_IsInvalidFieldType_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry IsInvalidSyntax(
        Directive isDirective,
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schema)
    {
        var coordinate = argument.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_IsInvalidSyntax, coordinate.ToString(), schema.Name)
            .SetCode(LogEntryCodes.IsInvalidSyntax)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(isDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_IsInvalidSyntax_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry IsInvalidUsage(
        Directive isDirective,
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schema)
    {
        var coordinate = argument.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_IsInvalidUsage, coordinate.ToString(), schema.Name)
            .SetCode(LogEntryCodes.IsInvalidUsage)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(isDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_IsInvalidUsage_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry KeyDirectiveInFieldsArgument(
        MutableComplexTypeDefinition type,
        Directive keyDirective,
        ImmutableArray<string> fieldNamePath,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_KeyDirectiveInFieldsArgument,
                type.Name,
                schema.Name,
                string.Join(".", fieldNamePath))
            .SetCode(LogEntryCodes.KeyDirectiveInFieldsArgument)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(type.Coordinate)
            .SetTypeSystemMember(keyDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_KeyDirectiveInFieldsArgument_Resolution,
                type.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry KeyFieldsSelectInvalidType(
        MutableOutputFieldDefinition keyField,
        Directive keyDirective,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_KeyFieldsSelectInvalidType,
                type.Name,
                schema.Name,
                keyField.Coordinate.ToString())
            .SetCode(LogEntryCodes.KeyFieldsSelectInvalidType)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(type.Coordinate)
            .SetTypeSystemMember(keyDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_KeyFieldsSelectInvalidType_Resolution,
                keyField.Coordinate,
                type.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry KeyInvalidArguments(
        Directive keyDirective,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema,
        ImmutableArray<string> errors)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_KeyInvalidArguments,
                type.Name,
                schema.Name,
                string.Join(" ", errors))
            .SetCode(LogEntryCodes.KeyInvalidArguments)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(type.Coordinate)
            .SetTypeSystemMember(keyDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_KeyInvalidArguments_Resolution,
                type.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry KeyInvalidFields(
        Directive keyDirective,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema,
        ImmutableArray<string> errors)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_KeyInvalidFields, type.Name, schema.Name)
            .SetCode(LogEntryCodes.KeyInvalidFields)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(type.Coordinate)
            .SetTypeSystemMember(keyDirective)
            .SetSchema(schema)
            .SetExtension("errors", errors)
            .SetExtensionsFormatter(ErrorFormatter)
            .SetResolution(
                LogEntryHelper_KeyInvalidFields_Resolution,
                type.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry KeyInvalidFieldsType(
        Directive keyDirective,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema)
    {
        var coordinate = type.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_KeyInvalidFieldsType, coordinate.ToString(), schema.Name)
            .SetCode(LogEntryCodes.KeyInvalidFieldsType)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(keyDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_KeyInvalidFieldsType_Resolution,
                type.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry KeyInvalidSyntax(
        MutableComplexTypeDefinition type,
        Directive keyDirective,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_KeyInvalidSyntax,
                type.Name,
                schema.Name)
            .SetCode(LogEntryCodes.KeyInvalidSyntax)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(type.Coordinate)
            .SetTypeSystemMember(keyDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_KeyInvalidSyntax_Resolution,
                type.Name,
                schema.Name)
            .Build();
    }

    public static LogEntry LookupMustHaveArguments(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_LookupMustHaveArguments,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.LookupMustHaveArguments)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_LookupMustHaveArguments_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry LookupReturnsList(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_LookupReturnsList,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.LookupReturnsList)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_LookupReturnsList_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry LookupReturnsNonNullableType(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_LookupReturnsNonNullableType,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.LookupReturnsNonNullableType)
            .SetSeverity(LogSeverity.Warning)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_LookupReturnsNonNullableType_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry NonNullInputFieldIsInaccessible(
        MutableInputFieldDefinition inputField,
        SchemaCoordinate coordinate,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_NonNullInputFieldIsInaccessible,
                coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.NonNullInputFieldIsInaccessible)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(inputField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_NonNullInputFieldIsInaccessible_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry NoQueries(
        MutableObjectTypeDefinition queryType,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_NoQueries)
            .SetCode(LogEntryCodes.NoQueries)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(queryType)
            .SetSchema(schema)
            .SetResolution(LogEntryHelper_NoQueries_Resolution)
            .Build();
    }

    public static LogEntry OptInFeatureStabilityMismatch(
        string feature,
        MutableSchemaDefinition schemaA,
        string stabilityA,
        MutableSchemaDefinition schemaB,
        string stabilityB)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_OptInFeatureStabilityMismatch,
                feature,
                schemaA.Name,
                stabilityA,
                schemaB.Name,
                stabilityB)
            .SetCode(LogEntryCodes.OptInFeatureStabilityMismatch)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schemaA)
            .SetResolution(
                LogEntryHelper_OptInFeatureStabilityMismatch_Resolution,
                feature,
                schemaA.Name,
                schemaB.Name)
            .Build();
    }

    public static LogEntry OutputFieldTypesNotMergeable(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schemaA,
        MutableOutputFieldDefinition otherField,
        MutableSchemaDefinition schemaB)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_OutputFieldTypesNotMergeable,
                field.Coordinate,
                schemaA.Name,
                schemaB.Name)
            .SetCode(LogEntryCodes.OutputFieldTypesNotMergeable)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schemaA)
            .SetResolution(
                TypesNotMergeableResolution(
                    LogEntryHelper_OutputFieldTypesNotMergeable_Resolution,
                    field.Coordinate,
                    schemaA,
                    field.Type,
                    schemaB,
                    otherField.Type))
            .Build();
    }

    public static LogEntry OverrideFromSelf(
        Directive overrideDirective,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        var coordinate = field.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_OverrideFromSelf, coordinate.ToString(), schema.Name)
            .SetCode(LogEntryCodes.OverrideFromSelf)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(overrideDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_OverrideFromSelf_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry OverrideOnInterface(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_OverrideOnInterface,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.OverrideOnInterface)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_OverrideOnInterface_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ProvidesDirectiveInFieldsArgument(
        ImmutableArray<string> fieldNamePath,
        Directive providesDirective,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        var coordinate = field.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ProvidesDirectiveInFieldsArgument,
                coordinate.ToString(),
                schema.Name,
                string.Join(".", fieldNamePath))
            .SetCode(LogEntryCodes.ProvidesDirectiveInFieldsArgument)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(providesDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ProvidesDirectiveInFieldsArgument_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ProvidesFieldsHasArguments(
        MutableOutputFieldDefinition providedField,
        Directive providesDirective,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        var coordinate = field.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ProvidesFieldsHasArguments,
                coordinate.ToString(),
                schema.Name,
                providedField.Coordinate.ToString())
            .SetCode(LogEntryCodes.ProvidesFieldsHasArguments)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(providesDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ProvidesFieldsHasArguments_Resolution,
                providedField.Coordinate,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ProvidesFieldsMissingExternal(
        MutableOutputFieldDefinition providedField,
        Directive providesDirective,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        var coordinate = field.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ProvidesFieldsMissingExternal,
                coordinate.ToString(),
                schema.Name,
                providedField.Coordinate.ToString())
            .SetCode(LogEntryCodes.ProvidesFieldsMissingExternal)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(providesDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ProvidesFieldsMissingExternal_Resolution,
                providedField.Coordinate,
                schema.Name,
                coordinate)
            .Build();
    }

    public static LogEntry ProvidesInvalidFields(
        Directive providesDirective,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema,
        ImmutableArray<string> errors)
    {
        var coordinate = field.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ProvidesInvalidFields, coordinate.ToString(), schema.Name)
            .SetCode(LogEntryCodes.ProvidesInvalidFields)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(providesDirective)
            .SetSchema(schema)
            .SetExtension("errors", errors)
            .SetExtensionsFormatter(ErrorFormatter)
            .SetResolution(
                LogEntryHelper_ProvidesInvalidFields_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ProvidesInvalidFieldsType(
        Directive providesDirective,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        var coordinate = field.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ProvidesInvalidFieldsType,
                coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.ProvidesInvalidFieldsType)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(providesDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ProvidesInvalidFieldsType_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ProvidesInvalidSyntax(
        Directive providesDirective,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        var coordinate = field.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_ProvidesInvalidSyntax, coordinate.ToString(), schema.Name)
            .SetCode(LogEntryCodes.ProvidesInvalidSyntax)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(providesDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ProvidesInvalidSyntax_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry ProvidesOnNonCompositeField(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ProvidesOnNonCompositeField,
                field.Coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.ProvidesOnNonCompositeField)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ProvidesOnNonCompositeField_Resolution,
                field.Coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry EventStreamMessageInvalidFields(
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema,
        ImmutableArray<string> errors)
    {
        var coordinate = field.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_EventStreamMessageInvalidFields, coordinate.ToString(), schema.Name)
            .SetCode(LogEntryCodes.EventStreamMessageInvalidFields)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetExtension("errors", errors)
            .SetExtensionsFormatter(ErrorFormatter)
            .SetResolution(
                LogEntryHelper_EventStreamMessageInvalidFields_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry QueryRootTypeInaccessible(
        ITypeDefinition type,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_QueryRootTypeInaccessible, schema.Name)
            .SetCode(LogEntryCodes.QueryRootTypeInaccessible)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(type)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_QueryRootTypeInaccessible_Resolution,
                schema.Name)
            .Build();
    }

    public static LogEntry ReferenceToDeprecatedType(
        MutableOutputFieldDefinition outputField,
        string typeName,
        string referencedTypeName,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ReferenceToDeprecatedType,
                outputField.Name,
                typeName,
                referencedTypeName)
            .SetCode(LogEntryCodes.ReferenceToDeprecatedType)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(outputField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ReferenceToDeprecatedType_Resolution,
                typeName,
                outputField.Name)
            .Build();
    }

    public static LogEntry ReferenceToInaccessibleTypeFromFieldArgument(
        MutableInputFieldDefinition argument,
        MutableOutputFieldDefinition field,
        string referencedTypeName,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ReferenceToInaccessibleTypeFromFieldArgument,
                argument.Name,
                field.Coordinate.ToString(),
                referencedTypeName)
            .SetCode(LogEntryCodes.ReferenceToInaccessibleType)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(argument)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ReferenceToInaccessibleTypeFromFieldArgument_Resolution,
                referencedTypeName,
                argument.Name,
                field.Coordinate)
            .Build();
    }

    public static LogEntry ReferenceToInaccessibleTypeFromInputField(
        MutableInputFieldDefinition inputField,
        string typeName,
        string referencedTypeName,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ReferenceToInaccessibleTypeFromInputField,
                inputField.Name,
                typeName,
                referencedTypeName)
            .SetCode(LogEntryCodes.ReferenceToInaccessibleType)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(inputField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ReferenceToInaccessibleTypeFromInputField_Resolution,
                referencedTypeName,
                typeName,
                inputField.Name)
            .Build();
    }

    public static LogEntry ReferenceToInaccessibleTypeFromOutputField(
        MutableOutputFieldDefinition outputField,
        string typeName,
        string referencedTypeName,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ReferenceToInaccessibleTypeFromOutputField,
                outputField.Name,
                typeName,
                referencedTypeName)
            .SetCode(LogEntryCodes.ReferenceToInaccessibleType)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(outputField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ReferenceToInaccessibleTypeFromOutputField_Resolution,
                referencedTypeName,
                typeName,
                outputField.Name)
            .Build();
    }

    public static LogEntry ReferenceToInternalType(
        MutableOutputFieldDefinition outputField,
        string typeName,
        string referencedTypeName,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_ReferenceToInternalType,
                outputField.Name,
                typeName,
                referencedTypeName)
            .SetCode(LogEntryCodes.ReferenceToInternalType)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(outputField)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_ReferenceToInternalType_Resolution,
                typeName,
                outputField.Name)
            .Build();
    }

    public static LogEntry RequireContextDefaultValue(
        Directive requireDirective,
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schema)
    {
        var coordinate = argument.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_RequireContextDefaultValue,
                coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.RequireContextDefaultValue)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(requireDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_RequireContextDefaultValue_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry RequireContextNotSet(
        Directive requireDirective,
        MutableInputFieldDefinition argument,
        string contextName,
        MutableSchemaDefinition schema)
    {
        var coordinate = argument.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_RequireContextNotSet,
                coordinate.ToString(),
                schema.Name,
                contextName)
            .SetCode(LogEntryCodes.RequireContextNotSet)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(requireDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_RequireContextNotSet_Resolution,
                contextName,
                schema.Name,
                coordinate)
            .Build();
    }

    public static LogEntry RequireContextOnInterface(
        Directive requireDirective,
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schema)
    {
        var coordinate = argument.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_RequireContextOnInterface,
                coordinate.ToString(),
                schema.Name)
            .SetCode(LogEntryCodes.RequireContextOnInterface)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(requireDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_RequireContextOnInterface_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry RequireInvalidFields(
        Directive requireDirective,
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition sourceSchema,
        ImmutableArray<string> errors)
    {
        var coordinate = argument.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_RequireInvalidFields,
                coordinate.ToString(),
                sourceSchema.Name)
            .SetCode(LogEntryCodes.RequireInvalidFields)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(requireDirective)
            .SetSchema(sourceSchema)
            .SetExtension("errors", errors)
            .SetExtensionsFormatter(ErrorFormatter)
            .SetResolution(
                LogEntryHelper_RequireInvalidFields_Resolution,
                coordinate,
                sourceSchema.Name)
            .Build();
    }

    public static LogEntry RequireInvalidFieldType(
        Directive requireDirective,
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schema)
    {
        var coordinate = argument.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_RequireInvalidFieldType, coordinate.ToString(), schema.Name)
            .SetCode(LogEntryCodes.RequireInvalidFieldType)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(requireDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_RequireInvalidFieldType_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry RequireInvalidSyntax(
        Directive requireDirective,
        MutableInputFieldDefinition argument,
        MutableSchemaDefinition schema)
    {
        var coordinate = argument.Coordinate;

        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_RequireInvalidSyntax, coordinate.ToString(), schema.Name)
            .SetCode(LogEntryCodes.RequireInvalidSyntax)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetTypeSystemMember(requireDirective)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_RequireInvalidSyntax_Resolution,
                coordinate,
                schema.Name)
            .Build();
    }

    public static LogEntry RootMutationUsed(MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_RootMutationUsed, schema.Name)
            .SetCode(LogEntryCodes.RootMutationUsed)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(schema)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_RootMutationUsed_Resolution,
                schema.Name)
            .Build();
    }

    public static LogEntry RootQueryUsed(MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_RootQueryUsed, schema.Name)
            .SetCode(LogEntryCodes.RootQueryUsed)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(schema)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_RootQueryUsed_Resolution,
                schema.Name)
            .Build();
    }

    public static LogEntry RootSubscriptionUsed(MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_RootSubscriptionUsed, schema.Name)
            .SetCode(LogEntryCodes.RootSubscriptionUsed)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(schema)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_RootSubscriptionUsed_Resolution,
                schema.Name)
            .Build();
    }

    public static LogEntry SpecifiedByUrlMismatch(
        IScalarTypeDefinition scalarType,
        MutableSchemaDefinition schemaA,
        string? specifiedByUrlA,
        MutableSchemaDefinition schemaB,
        string? specifiedByUrlB)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_SpecifiedByUrlMismatch,
                scalarType.Name,
                schemaA.Name,
                specifiedByUrlA ?? "null",
                schemaB.Name,
                specifiedByUrlB ?? "null")
            .SetCode(LogEntryCodes.SpecifiedByUrlMismatch)
            .SetSeverity(LogSeverity.Warning)
            .SetTypeSystemMember(scalarType)
            .SetSchema(schemaA)
            .SetResolution(
                LogEntryHelper_SpecifiedByUrlMismatch_Resolution,
                scalarType.Name,
                schemaA.Name,
                schemaB.Name)
            .Build();
    }

    public static LogEntry TypeKindMismatch(
        ITypeDefinition type,
        MutableSchemaDefinition schemaA,
        string typeKindA,
        MutableSchemaDefinition schemaB,
        string typeKindB)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_TypeKindMismatch,
                type.Name,
                schemaA.Name,
                typeKindA,
                schemaB.Name,
                typeKindB)
            .SetCode(LogEntryCodes.TypeKindMismatch)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(type)
            .SetSchema(schemaA)
            .SetResolution(
                LogEntryHelper_TypeKindMismatch_Resolution,
                type.Name,
                schemaA.Name,
                schemaB.Name)
            .Build();
    }

    public static LogEntry UnreachableSourceField(
        MutableOutputFieldDefinition field,
        MutableComplexTypeDefinition type,
        MutableSchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_UnreachableSourceField,
                field.Coordinate.ToString(),
                schema.Name,
                type.Name)
            .SetCode(LogEntryCodes.UnreachableSourceField)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .SetResolution(
                LogEntryHelper_UnreachableSourceField_Resolution,
                type.Name,
                schema.Name,
                field.Coordinate)
            .Build();
    }

    private static string ErrorFormatter(ImmutableDictionary<string, object?> extensions)
    {
        var errors = (IEnumerable<string>)extensions["errors"]!;
        return "- " + string.Join($"{Environment.NewLine}- ", errors);
    }

    public static LogEntry RouterContextFieldDeclaredTwice(
        SchemaCoordinate coordinate,
        string firstOwnerName,
        string secondOwnerName,
        ISchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_RouterContextFieldDeclaredTwice,
                coordinate,
                firstOwnerName,
                secondOwnerName)
            .SetCode(LogEntryCodes.RouterContextFieldDeclaredTwice)
            .SetSeverity(LogSeverity.Error)
            .SetCoordinate(coordinate)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry RouterContextFieldMultipleBindings(
        MutableInputFieldDefinition field,
        IEnumerable<string> directiveNames,
        ISchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_RouterContextFieldMultipleBindings,
                field.Coordinate,
                string.Join(", ", directiveNames.Select(static n => $"'@{n}'")))
            .SetCode(LogEntryCodes.RouterContextFieldMultipleBindings)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry RouterContextFieldUnbound(
        MutableInputFieldDefinition field,
        ISchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_RouterContextFieldUnbound, field.Coordinate)
            .SetCode(LogEntryCodes.RouterContextFieldUnbound)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry RouterContextInvalidGraphQL(
        string exceptionMessage,
        ISchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_RouterContextInvalidGraphQL, exceptionMessage)
            .SetCode(LogEntryCodes.RouterContextInvalidGraphQL)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry RouterContextNestedRoot(
        MutableInputObjectTypeDefinition type,
        MutableInputFieldDefinition field,
        ISchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_RouterContextNestedRoot, type.Name, schema.Name, field.Coordinate)
            .SetCode(LogEntryCodes.RouterContextNestedRoot)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry RouterContextTypeShared(
        MutableInputObjectTypeDefinition type,
        ISchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_RouterContextTypeShared, type.Name, schema.Name)
            .SetCode(LogEntryCodes.RouterContextTypeShared)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(type)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry RouterContextPathInvalid(
        string path,
        Directive bindingDirective,
        MutableInputFieldDefinition field,
        ISchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(
                LogEntryHelper_RouterContextPathInvalid,
                path,
                bindingDirective.Name,
                field.Coordinate)
            .SetCode(LogEntryCodes.RouterContextPathInvalid)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(field)
            .SetSchema(schema)
            .Build();
    }

    public static LogEntry RouterContextTypeClash(
        ITypeDefinition type,
        ISchemaDefinition schema)
    {
        return LogEntryBuilder.New()
            .SetMessage(LogEntryHelper_RouterContextTypeClash, type.Name)
            .SetCode(LogEntryCodes.RouterContextTypeClash)
            .SetSeverity(LogSeverity.Error)
            .SetTypeSystemMember(type)
            .SetSchema(schema)
            .Build();
    }
}
