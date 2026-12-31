using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using HotChocolate.Language;
using HotChocolate.Types;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace HotChocolate.Adapters.OpenApi;

internal sealed class DynamicOpenApiDocumentTransformer
    : IOpenApiDocumentTransformer,
      IDynamicOpenApiDocumentTransformer
{
    private const string JsonContentType = "application/json";

    private List<EndpointDescriptor> _endpoints = [];
    private List<ComponentDescriptor> _models = [];
    private List<ComponentDescriptor> _inputComponents = [];

    public Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        foreach (var operation in _endpoints)
        {
            AddOperation(document, operation.Path, operation.HttpMethod, operation.Operation);
        }

        foreach (var component in _models)
        {
            AddComponent(document, component.SchemaName, component.Schema);
        }

        foreach (var component in _inputComponents)
        {
            AddComponent(document, component.SchemaName, component.Schema);
        }

        return Task.CompletedTask;
    }

    public void AddDefinitions(
        OpenApiEndpointDefinition[] endpoints,
        OpenApiModelDefinition[] models,
        IDictionary<string, OpenApiModelDefinition> modelsByName,
        ISchemaDefinition schema,
        IOpenApiDiagnosticEvents events)
    {
        var (endpointDescriptors, modelDescriptors, inputComponents) =
            new DocumentBuilder(schema, modelsByName, events).Build(endpoints, models);

        _endpoints = endpointDescriptors;
        _models = modelDescriptors;
        _inputComponents = inputComponents;
    }

    private static void AddComponent(
        OpenApiDocument document,
        string schemaName,
        IOpenApiSchema schema)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();

        document.Components.Schemas.TryAdd(schemaName, schema);
    }

    private static void AddOperation(
        OpenApiDocument document,
        string path,
        string httpMethod,
        OpenApiOperation operation)
    {
        if (!document.Paths.TryGetValue(path, out var pathItem))
        {
            pathItem = new OpenApiPathItem { Operations = [] };

            document.Paths.Add(path, pathItem);
        }

        if (pathItem.Operations is null)
        {
            throw new InvalidOperationException($"Expected {nameof(pathItem.Operations)} to be initialized.");
        }

        var method = GetHttpMethod(httpMethod);

        pathItem.Operations[method] = operation;
    }

    private static HttpMethod GetHttpMethod(string httpMethod)
    {
        return httpMethod.ToUpperInvariant() switch
        {
            "GET" => HttpMethod.Get,
            "POST" => HttpMethod.Post,
            "PUT" => HttpMethod.Put,
            "DELETE" => HttpMethod.Delete,
            "PATCH" => HttpMethod.Patch,
            _ => throw new NotSupportedException($"HTTP method '{httpMethod}' is not supported.")
        };
    }

    private sealed record EndpointDescriptor(string Path, string HttpMethod, OpenApiOperation Operation);

    private sealed record ComponentDescriptor(string SchemaName, IOpenApiSchema Schema);

    private sealed class InputObjectPathTrie : Dictionary<string, InputObjectPathTrie>
    {
        public bool IsTerminal { get; private set; }

        public void Add(OpenApiEndpointDefinitionParameter parameter)
        {
            if (parameter.InputObjectPath is not { } inputObjectPath || inputObjectPath.Length == 0)
            {
                return;
            }

            var currentNode = this;

            foreach (var segment in inputObjectPath)
            {
                if (!currentNode.TryGetValue(segment, out var nextNode))
                {
                    nextNode = new InputObjectPathTrie();
                    currentNode[segment] = nextNode;
                }

                currentNode = nextNode;
            }

            currentNode.IsTerminal = true;
        }
    }

    // Owns the per-build state so each input type is registered as a component once and
    // ambient values (schema, models) are read from fields instead of threaded as parameters.
    private sealed class DocumentBuilder(
        ISchemaDefinition schema,
        IDictionary<string, OpenApiModelDefinition> modelsByName,
        IOpenApiDiagnosticEvents events)
    {
        private readonly ISchemaDefinition _schema = schema;
        private readonly IDictionary<string, OpenApiModelDefinition> _modelsByName = modelsByName;
        private readonly IOpenApiDiagnosticEvents _events = events;
        private readonly Dictionary<string, int> _operationIdUsages = [];
        private readonly Dictionary<string, IOpenApiSchema> _inputComponents = [];
        private readonly HashSet<string> _registeredInputNames = [];

        public (List<EndpointDescriptor> Endpoints, List<ComponentDescriptor> Models, List<ComponentDescriptor> InputComponents)
            Build(OpenApiEndpointDefinition[] endpoints, OpenApiModelDefinition[] models)
        {
            var endpointDescriptors = new List<EndpointDescriptor>();
            var modelDescriptors = new List<ComponentDescriptor>();

            foreach (var endpoint in endpoints)
            {
                try
                {
                    var endpointDescriptor = CreateEndpointDescriptor(endpoint);
                    endpointDescriptors.Add(endpointDescriptor);
                }
                catch (Exception exception)
                {
                    // If the construction of an endpoint descriptor fails, we skip over it and
                    // report why the endpoint is missing from the OpenAPI document.
                    var endpointName = endpoint.OperationDefinition.Name?.Value;

                    ReportError(
                        $"Endpoint '{endpointName}' could not be added to the OpenAPI document: "
                        + exception.Message,
                        endpoint);
                }
            }

            foreach (var model in models)
            {
                try
                {
                    var modelDescriptor = CreateModelDescriptor(model);
                    modelDescriptors.Add(modelDescriptor);
                }
                catch (Exception exception)
                {
                    // If the construction of an model descriptor fails, we skip over it and
                    // report why the model is missing from the OpenAPI document.
                    ReportError(
                        $"Model '{model.Name}' could not be added to the OpenAPI document: "
                        + exception.Message,
                        model);
                }
            }

            var inputComponents = _inputComponents
                .Select(kvp => new ComponentDescriptor(kvp.Key, kvp.Value))
                .ToList();

            return (endpointDescriptors, modelDescriptors, inputComponents);
        }

        private EndpointDescriptor CreateEndpointDescriptor(OpenApiEndpointDefinition endpoint)
        {
            var operation = new OpenApiOperation
            {
                Description = endpoint.Description,
                OperationId = CreateOperationId(endpoint.OperationDefinition.Name?.Value),
                Parameters = [],
                Responses = []
            };

            var bodyVariableName = endpoint.BodyVariableName;
            var bodyVariableTrie = new InputObjectPathTrie();

            foreach (var routeParameter in endpoint.RouteParameters)
            {
                var parameter = CreateOpenApiParameter(endpoint, routeParameter, ParameterLocation.Path);

                operation.Parameters.Add(parameter);

                if (routeParameter.VariableName == bodyVariableName && routeParameter.InputObjectPath is not null)
                {
                    bodyVariableTrie.Add(routeParameter);
                }
            }

            foreach (var queryParameter in endpoint.QueryParameters)
            {
                var parameter = CreateOpenApiParameter(endpoint, queryParameter, ParameterLocation.Query);

                operation.Parameters.Add(parameter);

                if (queryParameter.VariableName == bodyVariableName && queryParameter.InputObjectPath is not null)
                {
                    bodyVariableTrie.Add(queryParameter);
                }
            }

            if (bodyVariableName is not null)
            {
                var (graphqlType, _) = GetBodyVariableDetails(endpoint.OperationDefinition, bodyVariableName);

                // Expanded inline (not a $ref) so RemovePropertiesFromSchema can strip fields
                // bound to route or query parameters; a $ref has no inline properties to remove.
                IOpenApiSchema requestBodyType;

                if (graphqlType.NamedType() is IInputObjectTypeDefinition bodyInputObject
                    && !graphqlType.IsListType())
                {
                    requestBodyType = BuildInputObjectSchema(bodyInputObject, bodyVariableTrie);
                }
                else
                {
                    requestBodyType = CreateOpenApiSchemaForType(graphqlType);
                }

                RemovePropertiesFromSchema(requestBodyType, bodyVariableTrie);

                var requestBody = new OpenApiRequestBody
                {
                    Required = true,
#if NET11_0_OR_GREATER
                    Content = new Dictionary<string, IOpenApiMediaType>
                    {
                        [JsonContentType] = new OpenApiMediaType { Schema = requestBodyType }
                    }
#else
                    Content = new Dictionary<string, OpenApiMediaType>
                    {
                        [JsonContentType] = new() { Schema = requestBodyType }
                    }
#endif
                };

                operation.RequestBody = requestBody;
            }

            var responseBodySelection = endpoint.GetResponseBodySelection(_schema);
            var fieldType = responseBodySelection.FieldType
                ?? throw new InvalidOperationException("Expected to resolve the response field type.");

            var responseSchema = responseBodySelection.SelectionSet is not null
                ? CreateOpenApiSchemaForSelectionSet(
                    responseBodySelection.SelectionSet,
                    fieldType,
                    endpoint.LocalFragmentsByName)
                : CreateOpenApiSchemaForType(fieldType);

            var responseBody = new OpenApiMediaType
            {
                Schema = responseSchema
            };

            operation.Responses["200"] = new OpenApiResponse
            {
#if NET11_0_OR_GREATER
                Content = new ConcurrentDictionary<string, IOpenApiMediaType> { [JsonContentType] = responseBody }
#else
                Content = new ConcurrentDictionary<string, OpenApiMediaType> { [JsonContentType] = responseBody }
#endif
            };

            return new EndpointDescriptor(
                endpoint.Route,
                endpoint.HttpMethod,
                operation);
        }

        private ComponentDescriptor CreateModelDescriptor(OpenApiModelDefinition model)
        {
            if (!_schema.Types.TryGetType(model.FragmentDefinition.TypeCondition.Name.Value,
                out var typeCondition))
            {
                throw new InvalidOperationException("Expected to find type condition type in the schema.");
            }

            var componentSchema = CreateOpenApiSchemaForSelectionSet(
                model.FragmentDefinition.SelectionSet,
                (IOutputType)typeCondition,
                model.LocalFragmentsByName);

            componentSchema.Description = model.Description;

            return new ComponentDescriptor(model.Name, componentSchema);
        }

        private IOpenApiSchema CreateOpenApiSchemaForType(
            IType type,
            IValueNode? defaultValue = null)
        {
            if (type.IsListType())
            {
                var elementType = type.ElementType();
                var itemSchema = CreateOpenApiSchemaForType(elementType);

                itemSchema = ApplyNullability(itemSchema, elementType);

                return CreateArraySchema(itemSchema, defaultValue);
            }

            var namedType = type.NamedType();

            if (namedType is IScalarTypeDefinition scalarType)
            {
                return CreateScalarSchema(scalarType, defaultValue);
            }

            if (namedType is IEnumTypeDefinition enumType)
            {
                return CreateEnumSchema(enumType, defaultValue);
            }

            if (namedType is IInputObjectTypeDefinition inputObject)
            {
                return RegisterInputType(inputObject);
            }

            if (namedType is IObjectTypeDefinition objectType)
            {
                var schema = CreateObjectSchema();

                foreach (var field in objectType.Fields)
                {
                    if (field.IsIntrospectionField)
                    {
                        continue;
                    }

                    var fieldTypeSchema = CreateOpenApiSchemaForType(field.Type);

                    fieldTypeSchema = ApplyFieldMetadata(fieldTypeSchema, field.Description, field.IsDeprecated);

                    GetProperties(schema).Add(
                        field.Name,
                        ApplyNullability(fieldTypeSchema, field.Type));
                }

                schema.Description = objectType.Description;

                return schema;
            }

            if (namedType is IInterfaceTypeDefinition interfaceType)
            {
                var possibleTypes = _schema.GetPossibleTypes(interfaceType);
                var items = new List<IOpenApiSchema>();

                foreach (var possibleType in possibleTypes)
                {
                    var typeSchema = CreateOpenApiSchemaForType(possibleType);

                    items.Add(typeSchema);
                }

                var schema = CreateOneOfSchema(items);
                schema.Description = interfaceType.Description;

                return schema;
            }

            if (namedType is IUnionTypeDefinition unionType)
            {
                var items = new List<IOpenApiSchema>();

                foreach (var possibleType in unionType.Types)
                {
                    var typeSchema = CreateOpenApiSchemaForType(possibleType);

                    items.Add(typeSchema);
                }

                var schema = CreateOneOfSchema(items);
                schema.Description = unionType.Description;

                return schema;
            }

            throw new NotSupportedException();
        }

        private IOpenApiSchema RegisterInputType(IInputObjectTypeDefinition inputObject)
        {
            var name = inputObject.Name;

            // Register the name before building so a self- or mutual-reference resolves to a $ref.
            if (_registeredInputNames.Add(name))
            {
                _inputComponents[name] = BuildInputObjectSchema(inputObject, trie: null);
            }

            return CreateSchemaReference(name);
        }

        private OpenApiSchema BuildInputObjectSchema(
            IInputObjectTypeDefinition inputObject,
            InputObjectPathTrie? trie)
        {
            var schema = CreateObjectSchema();

            foreach (var field in inputObject.Fields)
            {
                if (field.IsIntrospectionField)
                {
                    continue;
                }

                if (field.Type.IsNonNullType())
                {
                    GetRequired(schema).Add(field.Name);
                }

                IOpenApiSchema fieldTypeSchema;

                if (trie is not null
                    && trie.TryGetValue(field.Name, out var childTrie)
                    && !childTrie.IsTerminal
                    && field.Type.NamedType() is IInputObjectTypeDefinition nestedInputObject
                    && !field.Type.IsListType())
                {
                    // A parameter is bound to a value nested in this field, so it must stay inline
                    // (not a shared $ref) so it can be stripped from this endpoint's body only.
                    fieldTypeSchema = BuildInputObjectSchema(nestedInputObject, childTrie);
                }
                else
                {
                    fieldTypeSchema = CreateOpenApiSchemaForType(field.Type);
                }

                fieldTypeSchema = ApplyFieldMetadata(fieldTypeSchema, field.Description, field.IsDeprecated);

                GetProperties(schema).Add(field.Name, fieldTypeSchema);
            }

            schema.Description = inputObject.Description;

            return schema;
        }

        private IOpenApiSchema CreateOpenApiSchemaForSelectionSet(
            SelectionSetNode selectionSet,
            IOutputType typeDefinition,
            IDictionary<string, FragmentDefinitionNode> localFragmentLookup,
            bool optional = false)
        {
            if (typeDefinition.IsListType())
            {
                var elementType = (IOutputType)typeDefinition.ElementType();
                var itemSchema = CreateOpenApiSchemaForSelectionSet(
                    selectionSet,
                    elementType,
                    localFragmentLookup,
                    optional);

                itemSchema = ApplyNullability(itemSchema, elementType);

                return CreateArraySchema(itemSchema, null);
            }

            var namedType = typeDefinition.NamedType();

            OpenApiSchema? fieldSchema = null;
            Dictionary<string, List<IOpenApiSchema>>? fragmentSchemasByType = null;

            foreach (var selection in selectionSet.Selections)
            {
                var isSelectionConditional = IsConditional(selection);

                if (selection is FieldNode field)
                {
                    var fieldName = field.Name.Value;
                    var responseName = field.Alias?.Value ?? fieldName;

                    IOutputType fieldType;

                    if (fieldName == IntrospectionFieldNames.TypeName)
                    {
                        fieldType = new NonNullType(_schema.Types["String"]);
                    }
                    else if (namedType is IComplexTypeDefinition complexType
                        && complexType.Fields.TryGetField(fieldName, out var fieldDefinition))
                    {
                        fieldType = fieldDefinition.Type;
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            $"Expected to find field '{fieldName}' on type '{namedType.Name}'.");
                    }

                    IOpenApiSchema typeSchema;
                    if (field.SelectionSet is not null)
                    {
                        typeSchema = CreateOpenApiSchemaForSelectionSet(
                            field.SelectionSet,
                            fieldType,
                            localFragmentLookup);
                    }
                    else
                    {
                        typeSchema = CreateOpenApiSchemaForType(fieldType);
                    }

                    fieldSchema ??= CreateObjectSchema();

                    if (!optional && !isSelectionConditional)
                    {
                        GetRequired(fieldSchema).Add(responseName);
                    }

                    typeSchema = ApplyNullability(typeSchema, fieldType);

                    GetProperties(fieldSchema).TryAdd(responseName, typeSchema);
                }
                else if (selection is InlineFragmentNode inlineFragment)
                {
                    var typeCondition = inlineFragment.TypeCondition is null
                        ? namedType
                        : _schema.Types[inlineFragment.TypeCondition.Name.Value];
                    var isDifferentType = !typeCondition.IsAssignableFrom(namedType);
                    var typeName = typeCondition.Name;

                    var typeConditionSchema = CreateOpenApiSchemaForSelectionSet(
                        inlineFragment.SelectionSet,
                        (IOutputType)typeCondition,
                        localFragmentLookup,
                        optional: optional || isDifferentType || isSelectionConditional);

                    fragmentSchemasByType ??= [];

                    if (!fragmentSchemasByType.TryGetValue(typeName, out var schemaList))
                    {
                        schemaList = [];
                        fragmentSchemasByType[typeName] = schemaList;
                    }

                    schemaList.Add(typeConditionSchema);
                }
                else if (selection is FragmentSpreadNode fragmentSpread)
                {
                    var fragmentName = fragmentSpread.Name.Value;

                    if (_modelsByName.TryGetValue(fragmentName, out var externalFragment))
                    {
                        var typeName = externalFragment.FragmentDefinition.TypeCondition.Name.Value;

                        fragmentSchemasByType ??= [];

                        if (!fragmentSchemasByType.TryGetValue(typeName, out var schemaList))
                        {
                            schemaList = [];
                            fragmentSchemasByType[typeName] = schemaList;
                        }

                        schemaList.Add(new OpenApiSchemaReference(fragmentName));
                    }
                    else
                    {
                        if (!localFragmentLookup.TryGetValue(fragmentName, out var fragment))
                        {
                            throw new InvalidOperationException(
                                $"Expected to find a definition for fragment '{fragmentName}'.");
                        }

                        var typeCondition = _schema.Types[fragment.TypeCondition.Name.Value];
                        var isDifferentType = !typeCondition.IsAssignableFrom(namedType);
                        var typeName = typeCondition.Name;

                        var typeConditionSchema = CreateOpenApiSchemaForSelectionSet(
                            fragment.SelectionSet,
                            (IOutputType)typeCondition,
                            localFragmentLookup,
                            optional: optional || isDifferentType || isSelectionConditional);

                        fragmentSchemasByType ??= [];

                        if (!fragmentSchemasByType.TryGetValue(typeName, out var schemaList))
                        {
                            schemaList = [];
                            fragmentSchemasByType[typeName] = schemaList;
                        }

                        schemaList.Add(typeConditionSchema);
                    }
                }
            }

            // Build fragment schemas - one entry per type (using allOf to combine multiple fragments on same type)
            var fragmentSchemas = fragmentSchemasByType?
                .Select(kvp => kvp.Value.Count == 1 ? kvp.Value[0] : CreateAllOfSchema(kvp.Value))
                .ToList();

            // Determine the final schema based on what we have
            return (fieldSchema, fragmentSchemas) switch
            {
                // Only field schema, no fragments
                (not null, null or { Count: 0 }) => fieldSchema,

                // Only one fragment schema, no field schema
                (null, { Count: 1 }) => fragmentSchemas[0],

                // Multiple fragment schemas (oneOf), no field schema
                (null, { Count: > 1 }) => CreateOneOfSchema(fragmentSchemas),

                // Field schema + multiple fragment schemas (allOf with oneOf)
                (not null, { Count: > 1 }) => CreateAllOfSchema([fieldSchema, CreateOneOfSchema(fragmentSchemas)]),

                // Field schema + single fragment schema (allOf)
                (not null, { Count: 1 }) => CreateAllOfSchema([fieldSchema, fragmentSchemas[0]]),

                // Should not happen, but handle gracefully
                _ => CreateObjectSchema()
            };
        }

        private OpenApiParameter CreateOpenApiParameter(
            OpenApiEndpointDefinition endpoint,
            OpenApiEndpointDefinitionParameter parameter,
            ParameterLocation location)
        {
            var (graphqlType, defaultValue) = GetParameterDetails(endpoint.OperationDefinition, parameter);

            return new OpenApiParameter
            {
                Name = parameter.Key,
                In = location,
                Required = graphqlType.IsNonNullType(),
                Schema = CreateOpenApiSchemaForType(graphqlType, defaultValue)
            };
        }

        private (IType Type, IValueNode? DefaultValue) GetParameterDetails(
            OperationDefinitionNode operation,
            OpenApiEndpointDefinitionParameter parameter)
        {
            var variable = operation.VariableDefinitions
                .FirstOrDefault(v => v.Variable.Name.Value == parameter.VariableName);

            if (variable is null)
            {
                throw new InvalidOperationException($"Expected to find variable named '{parameter.VariableName}'.");
            }

            var namedVariableType = variable.Type.NamedType().Name.Value;

            if (!_schema.Types.TryGetType<IInputType>(variable.Type, out var variableType))
            {
                throw new InvalidOperationException($"Expected to find type '{namedVariableType}'.");
            }

            if (parameter.InputObjectPath is not { } inputObjectPath)
            {
                if (variable.DefaultValue is { } defaultValue)
                {
                    return (variableType.NullableType(), defaultValue);
                }

                return (variableType, null);
            }

            var currentType = variableType.NamedType();
            IInputValueDefinition? lastField = null;

            foreach (var segment in inputObjectPath)
            {
                if (currentType is not IInputObjectTypeDefinition inputObject)
                {
                    throw new InvalidOperationException($"Expected '{currentType.Name}' to be an input object type.");
                }

                if (!inputObject.Fields.TryGetField(segment, out lastField))
                {
                    throw new InvalidOperationException(
                        $"Expected type '{currentType.Name}' to have a field named '{segment}'.");
                }

                currentType = lastField.Type.NamedType();
            }

            if (lastField is null)
            {
                throw new InvalidOperationException("Expected to resolve an input field through the inputObjectPath");
            }

            if (lastField.DefaultValue is { } inputFieldDefaultValue)
            {
                return (lastField.Type.NullableType(), inputFieldDefaultValue);
            }

            return (lastField.Type, null);
        }

        private (IType Type, IValueNode? DefaultValue) GetBodyVariableDetails(
            OperationDefinitionNode operation,
            string variableName)
        {
            var variable = operation.VariableDefinitions
                .FirstOrDefault(v => v.Variable.Name.Value == variableName);

            if (variable is null)
            {
                throw new InvalidOperationException($"Expected to find variable named '{variableName}'.");
            }

            var namedVariableType = variable.Type.NamedType().Name.Value;

            if (!_schema.Types.TryGetType<IInputType>(variable.Type, out var variableType))
            {
                throw new InvalidOperationException($"Expected to find type '{namedVariableType}'.");
            }

            if (variable.DefaultValue is { } defaultValue)
            {
                return (variableType.NullableType(), defaultValue);
            }

            return (variableType, null);
        }

        private string CreateOperationId(string? operationName)
        {
            var operationId = GetOperationId(operationName);

            if (!_operationIdUsages.TryGetValue(operationId, out var usage))
            {
                _operationIdUsages[operationId] = 0;

                return operationId;
            }

            usage++;
            _operationIdUsages[operationId] = usage;

            return $"{operationId}_{usage}";
        }

        private static IOpenApiSchema ApplyFieldMetadata(
            IOpenApiSchema schema,
            string? description,
            bool isDeprecated)
        {
            if (description is null && !isDeprecated)
            {
                return schema;
            }

            var target = schema is OpenApiSchema concreteSchema
                ? concreteSchema
                : CreateAllOfSchema([schema]);

            target.Deprecated = isDeprecated;

            if (description is not null)
            {
                target.Description = description;
            }

            return target;
        }

        private static IOpenApiSchema CreateSchemaReference(string name)
        {
            return new OpenApiSchemaReference(name);
        }

        private static OpenApiSchema CreateOneOfSchema(IList<IOpenApiSchema> schemas)
        {
            return new OpenApiSchema { OneOf = schemas };
        }

        private static OpenApiSchema CreateAllOfSchema(IList<IOpenApiSchema> schemas)
        {
            return new OpenApiSchema { AllOf = schemas };
        }

        private static OpenApiSchema CreateObjectSchema(IValueNode? defaultValue = null)
        {
            var schema = new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Properties = new Dictionary<string, IOpenApiSchema>(),
                Required = new HashSet<string>()
            };

            if (defaultValue is not null)
            {
                schema.Default = GetOpenApiValue(defaultValue);
            }

            return schema;
        }

        // OpenApiSchema declares Properties and Required as nullable; these accessors
        // return the collections CreateObjectSchema initializes.
        private static IDictionary<string, IOpenApiSchema> GetProperties(
            OpenApiSchema schema)
            => schema.Properties ??= new Dictionary<string, IOpenApiSchema>();

        private static ISet<string> GetRequired(OpenApiSchema schema)
            => schema.Required ??= new HashSet<string>();

        private static OpenApiSchema CreateArraySchema(
            IOpenApiSchema itemSchema,
            IValueNode? defaultValue)
        {
            var schema = new OpenApiSchema
            {
                Type = JsonSchemaType.Array,
                Items = itemSchema
            };

            if (defaultValue is not null)
            {
                schema.Default = GetOpenApiValue(defaultValue);
            }

            return schema;
        }

        private static OpenApiSchema CreateEnumSchema(IEnumTypeDefinition enumType, IValueNode? defaultValue)
        {
            var schema = new OpenApiSchema
            {
                Description = enumType.Description,
                Type = JsonSchemaType.String,
                Enum = enumType.Values.Select(JsonNode (v) => JsonValue.Create(v.Name)).ToList()
            };

            if (defaultValue is not null)
            {
                schema.Default = GetOpenApiValue(defaultValue);
            }

            return schema;
        }

        private static OpenApiSchema CreateScalarSchema(IScalarTypeDefinition scalarType, IValueNode? defaultValue)
        {
            var schema = new OpenApiSchema();

            if (scalarType.Name is not "ID" and not "String" and not "Int" and not "Float" and not "Boolean")
            {
                schema.Description = scalarType.Description;
            }

            var jsonSchemaTypes = GetJsonSchemaTypes(scalarType);

            if (jsonSchemaTypes.Count == 1)
            {
                schema.Type = jsonSchemaTypes[0];

                if (schema.Type == JsonSchemaType.String && !string.IsNullOrEmpty(scalarType.Pattern))
                {
                    schema.Pattern = scalarType.Pattern;
                }
            }
            else
            {
                schema.OneOf = jsonSchemaTypes
                    .ConvertAll(IOpenApiSchema (t) => new OpenApiSchema { Type = t });
            }

            schema.Format = GetJsonSchemaFormat(scalarType);
            schema.Pattern = GetJsonSchemaPattern(scalarType);

            if (defaultValue is not null)
            {
                schema.Default = GetOpenApiValue(defaultValue);
            }

            return schema;
        }

        private static string? GetJsonSchemaFormat(IScalarTypeDefinition scalarType)
        {
            var format = scalarType.Name switch
            {
                SpecScalarNames.Float.Name => "double",
                SpecScalarNames.Int.Name => "int32",
                _ => null
            };

            return format ?? scalarType.SpecifiedBy switch
            {
                "https://scalars.graphql.org/chillicream/byte.html" => "int8",
                "https://scalars.graphql.org/chillicream/date-time.html" => "date-time",
                "https://scalars.graphql.org/chillicream/date.html" => "date",
                "https://scalars.graphql.org/chillicream/duration.html" => "duration",
                "https://scalars.graphql.org/chillicream/local-date.html" => "date",
                "https://scalars.graphql.org/chillicream/long.html" => "int64",
                "https://scalars.graphql.org/chillicream/short.html" => "int16",
                "https://scalars.graphql.org/chillicream/unsigned-byte.html" => "uint8",
                "https://scalars.graphql.org/chillicream/unsigned-int.html" => "uint32",
                "https://scalars.graphql.org/chillicream/unsigned-long.html" => "uint64",
                "https://scalars.graphql.org/chillicream/unsigned-short.html" => "uint16",
                "https://scalars.graphql.org/chillicream/uri.html" => "uri",
                "https://scalars.graphql.org/chillicream/url.html" => "uri",
                "https://scalars.graphql.org/chillicream/uuid.html" => "uuid",
                _ => null
            };
        }

        private static string? GetJsonSchemaPattern(IScalarTypeDefinition scalarType)
        {
            var pattern = scalarType.SpecifiedBy switch
            {
                "https://scalars.graphql.org/chillicream/base64-string.html"
                    => @"^(?:[A-Za-z0-9+\/]{4})*(?:[A-Za-z0-9+\/]{2}==|[A-Za-z0-9+\/]{3}=)?$",
                "https://scalars.graphql.org/chillicream/date.html"
                    => @"^\d{4}-\d{2}-\d{2}$",
                "https://scalars.graphql.org/chillicream/date-time.html"
                    => @"^\d{4}-\d{2}-\d{2}[Tt]\d{2}:\d{2}:\d{2}(?:\.\d{1,9})?(?:[Zz]|[+-]\d{2}:\d{2})$",
                "https://scalars.graphql.org/chillicream/duration.html"
                    => @"^-?P(?:\d+W|(?=\d|T(?:\d|$))(?:\d+Y)?(?:\d+M)?(?:\d+D)?(?:T(?:\d+H)?(?:\d+M)?(?:\d+(?:\.\d+)?S)?)?)$",
                "https://scalars.graphql.org/chillicream/local-date.html"
                    => @"^\d{4}-\d{2}-\d{2}$",
                "https://scalars.graphql.org/chillicream/local-date-time.html"
                    => @"^\d{4}-\d{2}-\d{2}[Tt]\d{2}:\d{2}:\d{2}(?:\.\d{1,9})?$",
                "https://scalars.graphql.org/chillicream/local-time.html"
                    => @"^\d{2}:\d{2}:\d{2}(?:\.\d{1,9})?$",
                "https://scalars.graphql.org/chillicream/uuid.html"
                    => @"^[\da-fA-F]{8}-[\da-fA-F]{4}-[\da-fA-F]{4}-[\da-fA-F]{4}-[\da-fA-F]{12}$",
                _ => null
            };

            return pattern ?? scalarType.Pattern;
        }

        private static List<JsonSchemaType> GetJsonSchemaTypes(IScalarTypeDefinition scalarType)
        {
            var serializationType = scalarType.GetScalarSerializationType();

            var possibleTypes = new List<JsonSchemaType>();

            if (serializationType.HasFlag(ScalarSerializationType.String))
            {
                possibleTypes.Add(JsonSchemaType.String);
            }

            if (serializationType.HasFlag(ScalarSerializationType.Boolean))
            {
                possibleTypes.Add(JsonSchemaType.Boolean);
            }

            if (serializationType.HasFlag(ScalarSerializationType.Int))
            {
                possibleTypes.Add(JsonSchemaType.Integer);
            }

            if (serializationType.HasFlag(ScalarSerializationType.Float))
            {
                possibleTypes.Add(JsonSchemaType.Number);
            }

            if (serializationType.HasFlag(ScalarSerializationType.Object))
            {
                possibleTypes.Add(JsonSchemaType.Object);
            }

            if (serializationType.HasFlag(ScalarSerializationType.List))
            {
                possibleTypes.Add(JsonSchemaType.Array);
            }

            if (possibleTypes.Count > 0)
            {
                return possibleTypes;
            }

            return [JsonSchemaType.String];
        }

        private static JsonNode? GetOpenApiValue(IValueNode value)
        {
            return value switch
            {
                StringValueNode stringValue => JsonValue.Create(stringValue.Value),
                IntValueNode intValue => JsonValue.Create(intValue.ToInt64()),
                FloatValueNode floatValue => JsonValue.Create(floatValue.ToDouble()),
                BooleanValueNode boolValue => JsonValue.Create(boolValue.Value),
                EnumValueNode enumValue => JsonValue.Create(enumValue.Value),
                NullValueNode => null,
                ListValueNode listValue => new JsonArray(listValue.Items.Select(GetOpenApiValue).ToArray()),
                ObjectValueNode objectValue => new JsonObject(
                    objectValue.Fields.Select(f =>
                        new KeyValuePair<string, JsonNode?>(f.Name.Value, GetOpenApiValue(f.Value)))),
                _ => null
            };
        }

        private static IOpenApiSchema ApplyNullability(IOpenApiSchema schema, IType type)
        {
            if (!type.IsNonNullType())
            {
                if (schema is OpenApiSchemaReference schemaReference)
                {
                    return CreateAllOfSchema([
                        schemaReference,
                        new OpenApiSchema { Type = JsonSchemaType.Null }
                    ]);
                }

                if (schema is OpenApiSchema objectSchema)
                {
                    objectSchema.Type |= JsonSchemaType.Null;
                }
            }

            return schema;
        }

        private static bool IsConditional(ISelectionNode selection)
        {
            if (selection is FieldNode field)
            {
                return HasConditionalDirective(field.Directives);
            }

            if (selection is InlineFragmentNode inlineFragment)
            {
                return HasConditionalDirective(inlineFragment.Directives);
            }

            if (selection is FragmentSpreadNode fragmentSpread)
            {
                return HasConditionalDirective(fragmentSpread.Directives);
            }

            return false;
        }

        private static bool HasConditionalDirective(IReadOnlyList<DirectiveNode> directives)
        {
            foreach (var directive in directives)
            {
                if (directive.Name.Value is "skip" or "include")
                {
                    return true;
                }
            }

            return false;
        }

        private static void RemovePropertiesFromSchema(
            IOpenApiSchema schema,
            InputObjectPathTrie trie)
        {
            if (schema.Properties == null || schema.Properties.Count == 0)
            {
                return;
            }

            var propertiesToRemove = new List<string>();

            foreach (var (propertyName, propertySchema) in schema.Properties)
            {
                if (!trie.TryGetValue(propertyName, out var childTrie))
                {
                    continue;
                }

                if (childTrie.IsTerminal)
                {
                    propertiesToRemove.Add(propertyName);
                }
                else if (childTrie.Count > 0 && propertySchema.Properties != null)
                {
                    RemovePropertiesFromSchema(propertySchema, childTrie);
                }
            }

            foreach (var propertyName in propertiesToRemove)
            {
                schema.Properties.Remove(propertyName);
            }

            if (schema.Required != null)
            {
                foreach (var propertyName in propertiesToRemove)
                {
                    schema.Required.Remove(propertyName);
                }
            }
        }

        private static string GetOperationId(string? operationName)
        {
            if (string.IsNullOrEmpty(operationName))
            {
                return "unknown";
            }

            if (char.IsLower(operationName[0]))
            {
                return operationName;
            }

            return string.Create(operationName.Length, operationName, (span, str) =>
            {
                str.AsSpan().CopyTo(span);
                span[0] = char.ToLowerInvariant(span[0]);
            });
        }

        private void ReportError(string message, IOpenApiDefinition definition)
        {
            _events.ValidationErrors([new OpenApiDefinitionValidationError(message, definition)]);
        }
    }
}
