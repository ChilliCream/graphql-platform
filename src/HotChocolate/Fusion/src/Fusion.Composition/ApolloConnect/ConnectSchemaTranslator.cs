using System.Globalization;
using HotChocolate.Fusion.ApolloConnect.Mapping;
using HotChocolate.Fusion.ApolloFederation;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using HotChocolate.Utilities;
using ArgumentNames = HotChocolate.Fusion.WellKnownArgumentNames;
using DirectiveNames = HotChocolate.Fusion.WellKnownDirectiveNames;

namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// Translates the normalized Apollo connector applications on a source schema.
/// </summary>
internal sealed class ConnectSchemaTranslator(
    MutableSchemaDefinition schema,
    ConnectVersion version,
    ICompositionLog log)
{
    private readonly ConnectDirectiveTranslator _directives = new(schema, version);
    private readonly ConnectRouterContext _context = new(schema);
    private readonly TranslatedConnectDirectives _translated = new();
    private readonly HashSet<string> _ids = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, int> _lookupIndexes = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, int> _typeConnectorIndexes = [with(StringComparer.Ordinal)];

    public bool ValidateAuthoredSchema(string requiresName)
    {
        foreach (var link in schema.Directives["link"])
        {
            if (link.Arguments.TryGetValue("import", out var value)
                && value is ListValueNode imports
                && imports.Items.Any(IsContextImport))
            {
                log.Write(LogEntryHelper.ConnectContextImportNotSupported(schema));
                return false;
            }
        }

        foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
        {
            foreach (var field in type.Fields)
            {
                if (field.Directives.ContainsName(DirectiveNames.Batch))
                {
                    log.Write(
                        LogEntryHelper.ConnectAuthoredBatchNotSupported(field.Coordinate, schema));
                    return false;
                }

                // Apollo only drops @requires under the name the federation link gives it.
                if (requiresName != FederationDirectiveNames.Requires
                    && field.Directives.ContainsName(FederationDirectiveNames.Requires))
                {
                    log.Write(
                        LogEntryHelper.ConnectRequiresNotFederationRequires(
                            requiresName,
                            field.Coordinate,
                            schema));
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsContextImport(IValueNode value)
        => value is StringValueNode { Value: "@context" or "@fromContext" }
            || value is ObjectValueNode obj && obj.Fields.Any(static field =>
                field is
                {
                    Name.Value: "name",
                    Value: StringValueNode { Value: "@context" or "@fromContext" }
                });

    public void Translate(ConnectApplications applications)
    {
        schema.Features.Set(_translated);
        schema.Features.Set(_context);

        foreach (var source in applications.Sources)
        {
            try
            {
                var bindings = new ConnectBindings(version, source.Name, _context);
                bindings.Read(source);
                var directive = _directives.TranslateSource(source, bindings.Values);
                schema.Directives.Add(directive);
                _translated.Add(directive, null);
            }
            catch (ApolloMappingSyntaxException ex)
            {
                log.Write(LogEntryHelper.ConnectInvalidMapping(ex, null, schema));
            }
        }

        foreach (var connector in applications.Connectors)
        {
            try
            {
                TranslateConnector(connector);
            }
            catch (ApolloMappingSyntaxException ex)
            {
                log.Write(LogEntryHelper.ConnectInvalidMapping(ex, connector.Coordinate, schema));
            }
        }
    }

    private void TranslateConnector(ConnectApplication connector)
    {
        if (connector.Id is { } id)
        {
            if (!id.IsValidGraphQLName())
            {
                log.Write(LogEntryHelper.ConnectInvalidId(id, connector.Coordinate, schema));
                return;
            }

            if (!_ids.Add(id))
            {
                log.Write(LogEntryHelper.ConnectDuplicateId(id, connector.Coordinate, schema));
                return;
            }
        }

        if (connector.Selection is not { } text)
        {
            log.Write(LogEntryHelper.ConnectSelectionRequired(connector.Coordinate, schema));
            return;
        }

        if (schema.Types[connector.Coordinate.Name] is not MutableObjectTypeDefinition parent)
        {
            log.Write(LogEntryHelper.ConnectInvalidLocation(connector.Coordinate, schema));
            return;
        }

        var selection = ApolloMappingParser.Parse(text, version);
        var bindings = new ConnectBindings(version, connector.Source, _context);
        bindings.Read(connector, selection);
        var parentPaths = bindings.ParentPaths.ToArray();
        var batchPaths = bindings.BatchPaths.ToArray();
        if (parentPaths.Length > 0 && batchPaths.Length > 0)
        {
            log.Write(
                LogEntryHelper.ConnectConflictingRequestVariables(connector.Coordinate, schema));
            return;
        }

        var typeLevel = connector.Coordinate.MemberName is null;
        if (typeLevel
            && (connector.Entity == false || connector.Http is null))
        {
            log.Write(
                LogEntryHelper.ConnectInvalidTypeLevelConnector(connector.Coordinate, schema));
            return;
        }

        var field = connector.Coordinate.MemberName is { } member
            ? parent.Fields[member]
            : CreateLookup(parent, batchPaths.Length > 0);
        if (typeLevel)
        {
            field.Directives.Add(new Directive(schema.DirectiveDefinitions[DirectiveNames.Lookup]));
            field.Directives.Add(
                new Directive(schema.DirectiveDefinitions[DirectiveNames.Internal]));
        }

        var firstGeneratedArgument = field.Arguments.Count;
        if (!BindParentPaths(parent, field, parentPaths, typeLevel, bindings, connector.Coordinate))
        {
            return;
        }

        if (batchPaths.Length > 0 && !BindBatch(parent, field, batchPaths, bindings, connector))
        {
            return;
        }

        if (!typeLevel && connector.Entity == true && ReferenceEquals(parent, schema.QueryType))
        {
            AddEntityLookup(field, selection);
        }

        var directive = _directives.TranslateConnector(
            connector, text, selection, field.Type, bindings.Values);
        field.Directives.Add(directive);
        _translated.Add(directive, connector.Id);
        if (typeLevel)
        {
            var typeIndex = _typeConnectorIndexes.GetValueOrDefault(parent.Name);
            _typeConnectorIndexes[parent.Name] = typeIndex + 1;
            _translated.AddTypeConnector(directive, parent.Name, typeIndex);
        }

        foreach (var argument in field.Arguments.AsEnumerable().Skip(firstGeneratedArgument))
        {
            _translated.AddArgument(directive, argument);
        }
    }

    private MutableOutputFieldDefinition CreateLookup(
        MutableObjectTypeDefinition parent,
        bool batch)
    {
        if (schema.QueryType is not { } query)
        {
            query = new MutableObjectTypeDefinition("Query");
            schema.Types.Add(query);
            schema.QueryType = query;
        }

        var index = _lookupIndexes.GetValueOrDefault(parent.Name);
        string name;
        do
        {
            name = $"fusion__lookup_{parent.Name}_{index.ToString(CultureInfo.InvariantCulture)}";
            index++;
        }
        while (query.Fields.ContainsName(name));

        _lookupIndexes[parent.Name] = index;
        var field = new MutableOutputFieldDefinition(
            name,
            batch ? new ListType(new NonNullType(parent)) : parent);
        query.Fields.Add(field);
        return field;
    }

    private bool BindParentPaths(
        MutableObjectTypeDefinition parent,
        MutableOutputFieldDefinition field,
        string[][] paths,
        bool typeLevel,
        ConnectBindings bindings,
        SchemaCoordinate coordinate)
    {
        var distinctPaths = paths
            .Select(static p => string.Join('.', p))
            .Distinct(StringComparer.Ordinal);
        foreach (var path in distinctPaths)
        {
            if (path.Length == 0 || FindInputType(parent, path) is not { } type)
            {
                log.Write(
                    LogEntryHelper.ConnectInvalidParentPath(path, parent.Name, coordinate, schema));
                return false;
            }

            var baseName = $"fusion__{path.Replace('.', '_')}";
            var name = baseName;
            for (var i = 1; field.Arguments.ContainsName(name); i++)
            {
                name = $"{baseName}_{i.ToString(CultureInfo.InvariantCulture)}";
            }

            var directive = typeLevel ? DirectiveNames.Is : DirectiveNames.Require;
            AddArgument(field, name, type, directive, path);
            bindings.Bind($"$this.{path}", $"$args.{name}");
        }

        return true;
    }

    private bool BindBatch(
        MutableObjectTypeDefinition parent,
        MutableOutputFieldDefinition field,
        string[][] paths,
        ConnectBindings bindings,
        ConnectApplication connector)
    {
        if (connector.Coordinate.MemberName is not null || connector.Http is null)
        {
            log.Write(LogEntryHelper.ConnectInvalidBatchLocation(connector.Coordinate, schema));
            return false;
        }

        var keys = paths.Where(static path => path.Length > 0)
            .Select(static path => string.Join('.', path))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (keys.Length == 0)
        {
            log.Write(LogEntryHelper.ConnectBatchKeyRequired(connector.Coordinate, schema));
            return false;
        }

        var inputName = $"{field.Name}_key";
        for (var i = 1; schema.Types.ContainsName(inputName); i++)
        {
            inputName = $"{field.Name}_key_{i.ToString(CultureInfo.InvariantCulture)}";
        }

        var input = new MutableInputObjectTypeDefinition(inputName);
        foreach (var key in keys)
        {
            if (FindInputType(parent, key) is not { } type || key.Contains('.'))
            {
                log.Write(
                    LogEntryHelper.ConnectInvalidBatchKey(
                        key, parent.Name, connector.Coordinate, schema));
                return false;
            }

            input.Fields.Add(new MutableInputFieldDefinition(key, type));
        }

        schema.Types.Add(input);
        AddArgument(
            field,
            "batch",
            new NonNullType(new ListType(new NonNullType(input))),
            DirectiveNames.Is,
            $"{{ {string.Join(' ', keys)} }}");
        bindings.Bind("$batch", "$args.batch");
        field.Directives.Add(connector.Batch?.MaxSize is { } maxSize
            ? new Directive(
                schema.DirectiveDefinitions[DirectiveNames.Batch],
                new ArgumentAssignment(ArgumentNames.MaxSize, new IntValueNode(maxSize)))
            : new Directive(schema.DirectiveDefinitions[DirectiveNames.Batch]));
        return true;
    }

    private void AddEntityLookup(
        MutableOutputFieldDefinition field,
        ApolloMappingDocumentNode selection)
    {
        if (!field.Directives.ContainsName(DirectiveNames.Lookup))
        {
            field.Directives.Add(new Directive(schema.DirectiveDefinitions[DirectiveNames.Lookup]));
        }

        foreach (var argument in field.Arguments)
        {
            if (argument.Directives.ContainsName(DirectiveNames.Is))
            {
                continue;
            }

            var key = selection.Selection?.Items.OfType<ApolloAliasedValueNode>()
                .FirstOrDefault(alias => alias.Value is ApolloPathNode { Selection: null } path
                    && ReadsArgumentKey(path, argument.Name))?.Alias.Name ?? argument.Name;
            argument.Directives.Add(CreateArgumentDirective(DirectiveNames.Is, key));
        }
    }

    private static bool ReadsArgumentKey(ApolloPathNode path, string argument)
        => path.Head is ApolloKeyNode key && path.Steps.IsEmpty && key.Name == argument
            || path.Head is ApolloVariableNode { Name: "args" }
                && path.Steps is [ApolloKeyStepNode step] && step.Key.Name == argument;

    private static IInputType? FindInputType(MutableObjectTypeDefinition parent, string path)
    {
        IType? type = parent;
        foreach (var segment in path.Split('.'))
        {
            if (type.AsTypeDefinition() is not MutableComplexTypeDefinition complex
                || !complex.Fields.TryGetField(segment, out var field))
            {
                return null;
            }

            type = field.Type;
        }

        return type.NamedType() is IInputType ? type as IInputType : null;
    }

    private void AddArgument(
        MutableOutputFieldDefinition field,
        string name,
        IInputType type,
        string directive,
        string map)
    {
        var argument = new MutableInputFieldDefinition(name, type);
        argument.Directives.Add(CreateArgumentDirective(directive, map));
        field.Arguments.Add(argument);
    }

    private Directive CreateArgumentDirective(string directive, string map)
        => new(
            schema.DirectiveDefinitions[directive],
            new ArgumentAssignment(ArgumentNames.Field, map));
}
