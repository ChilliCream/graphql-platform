using HotChocolate.Configuration;
using HotChocolate.Features;
using HotChocolate.Internal;
using HotChocolate.Language;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;
using HotChocolate.Utilities;
using static HotChocolate.Properties.TypeResources;
using static HotChocolate.Types.Relay.NodeConstants;
using static HotChocolate.Types.Relay.NodeFieldResolvers;

namespace HotChocolate.Types.Relay;

/// <summary>
/// This type interceptor adds the fields <c>node</c> and the <c>nodes</c> to the query type.
/// </summary>
internal sealed class NodeFieldTypeInterceptor : TypeInterceptor
{
    private ITypeCompletionContext? _queryContext;
    private ObjectTypeConfiguration? _queryTypeConfig;
    private TypeReference _nodeType = null!;
    private TypeReference _lookupRef = null!;
    private TypeReference _shareableRef = null!;
    private TypeReference _inaccessibleRef = null!;
    private bool _registeredTypes;
    private GlobalObjectIdentificationOptions _options = null!;
    private IReadOnlySchemaOptions _schemaOptions = null!;

    internal override uint Position => uint.MaxValue - 100;

    // node fields that are marked inaccessible are always marked shareable as well.
    private bool MarkNodeFieldsShareable
        => _schemaOptions.ApplyShareableToNodeFields
            || _schemaOptions.ApplyInaccessibleToNodeFields;

    public override bool IsEnabled(IDescriptorContext context)
    {
        var feature = context.Features.Get<NodeSchemaFeature>();
        return feature?.Options.RegisterNodeInterface ?? false;
    }

    internal override void InitializeContext(
        IDescriptorContext context,
        TypeInitializer typeInitializer,
        TypeRegistry typeRegistry,
        TypeLookup typeLookup,
        TypeReferenceResolver typeReferenceResolver)
    {
        _nodeType = context.TypeInspector.GetTypeRef(typeof(NodeType));
        _lookupRef = context.TypeInspector.GetTypeRef(typeof(Lookup));
        _shareableRef = context.TypeInspector.GetTypeRef(typeof(Shareable));
        _inaccessibleRef = context.TypeInspector.GetTypeRef(typeof(Inaccessible));
        _options = context.Features.GetRequired<NodeSchemaFeature>().Options;
        _schemaOptions = context.Options;
    }

    public override IEnumerable<TypeReference> RegisterMoreTypes(
        IReadOnlyCollection<ITypeDiscoveryContext> discoveryContexts)
    {
        if (!_registeredTypes)
        {
            yield return _nodeType;

            var nodeFieldIsLookup = _options.AddNodeField && _options.MarkNodeFieldAsLookup;
            var anyNodeFieldCreated = _options.AddNodeField || _options.AddNodesField;

            if (nodeFieldIsLookup)
            {
                yield return _lookupRef;
            }

            if ((nodeFieldIsLookup || MarkNodeFieldsShareable) && anyNodeFieldCreated)
            {
                yield return _shareableRef;
            }

            if (_schemaOptions.ApplyInaccessibleToNodeFields && anyNodeFieldCreated)
            {
                yield return _inaccessibleRef;
            }

            _registeredTypes = true;
        }
    }

    public override void OnAfterResolveRootType(
        ITypeCompletionContext completionContext,
        ObjectTypeConfiguration configuration,
        OperationType operationType)
    {
        if (operationType is OperationType.Query)
        {
            _queryContext = completionContext;
            _queryTypeConfig = configuration;
        }
    }

    public override void OnBeforeCompleteTypes()
    {
        if (_queryContext is not null && _queryTypeConfig is not null)
        {
            var typeInspector = _queryContext.TypeInspector;
            var serializer = _queryContext.DescriptorContext.NodeIdSerializerAccessor;

            // the nodes fields shall be chained in after the introspection fields,
            // so we first get the index of the last introspection field,
            // which is __typename
            var typeNameField = _queryTypeConfig.Fields.First(t =>
                t.Name.EqualsOrdinal(IntrospectionFieldNames.TypeName) && t.IsIntrospectionField);
            var index = _queryTypeConfig.Fields.IndexOf(typeNameField);
            var maxAllowedNodes = _options.MaxAllowedNodeBatchSize;
            var markNodeFieldShareable = MarkNodeFieldsShareable;
            var markNodeFieldInaccessible = _schemaOptions.ApplyInaccessibleToNodeFields;
            var nodeFieldInserted = false;

            if (_options.AddNodeField)
            {
                CreateNodeField(
                    typeInspector,
                    serializer,
                    _queryTypeConfig.Fields,
                    index + 1,
                    _options.MarkNodeFieldAsLookup,
                    markNodeFieldShareable,
                    markNodeFieldInaccessible);
                nodeFieldInserted = true;
            }

            if (_options.AddNodesField)
            {
                CreateNodesField(
                    typeInspector,
                    serializer,
                    _queryTypeConfig.Fields,
                    nodeFieldInserted ? index + 2 : index + 1,
                    maxAllowedNodes,
                    markNodeFieldShareable,
                    markNodeFieldInaccessible);
            }
        }
    }

    private static void CreateNodeField(
        ITypeInspector typeInspector,
        INodeIdSerializerAccessor serializerAccessor,
        IList<ObjectFieldConfiguration> fields,
        int index,
        bool markNodeFieldAsLookup,
        bool markNodeFieldShareable,
        bool markNodeFieldInaccessible)
    {
        var node = typeInspector.GetTypeRef(typeof(NodeType));
        var id = typeInspector.GetTypeRef(typeof(NonNullType<IdType>));

        var field = new ObjectFieldConfiguration(
            Node,
            Relay_NodeField_Description,
            node)
        {
            Arguments =
            {
                new ArgumentConfiguration(Id, Relay_NodeField_Id_Description, id)
            },
            MiddlewareConfigurations =
            {
                new FieldMiddlewareConfiguration(_ =>
                {
                    INodeIdSerializer? serializer = null;
                    return async context =>
                    {
                        serializer ??= serializerAccessor.Serializer;
                        await ResolveSingleNodeAsync(context, serializer).ConfigureAwait(false);
                    };
                })
            },
            Flags = CoreFieldFlags.ParallelExecutable | CoreFieldFlags.GlobalIdNodeField
        };

        if (markNodeFieldAsLookup)
        {
            field.AddDirective(Lookup.Instance, typeInspector);
        }

        if (markNodeFieldShareable || markNodeFieldAsLookup)
        {
            field.AddDirective(Shareable.Instance, typeInspector);
        }

        if (markNodeFieldInaccessible)
        {
            field.AddDirective(Inaccessible.Instance, typeInspector);
        }

        // In the projection interceptor we want to change the context data on this field
        // after the field is completed. We need at least 1 element on the context data to avoid
        // it being replaced with ReadOnlyFeatureCollection.Default
        field.TouchFeatures();

        fields.Insert(index, field);
    }

    private static void CreateNodesField(
        ITypeInspector typeInspector,
        INodeIdSerializerAccessor serializerAccessor,
        IList<ObjectFieldConfiguration> fields,
        int index,
        int maxAllowedNodes,
        bool markNodeFieldShareable,
        bool markNodeFieldInaccessible)
    {
        var nodes = typeInspector.GetTypeRef(typeof(NonNullType<ListType<NodeType>>));
        var ids = typeInspector.GetTypeRef(typeof(NonNullType<ListType<NonNullType<IdType>>>));

        var field = new ObjectFieldConfiguration(
            Nodes,
            Relay_NodesField_Description,
            nodes)
        {
            Arguments =
            {
                new ArgumentConfiguration(Ids, Relay_NodesField_Ids_Description, ids)
            },
            MiddlewareConfigurations =
            {
                new FieldMiddlewareConfiguration(_ =>
                {
                    INodeIdSerializer? serializer = null;
                    return async context =>
                    {
                        serializer ??= serializerAccessor.Serializer;
                        await ResolveManyNodeAsync(context, serializer, maxAllowedNodes).ConfigureAwait(false);
                    };
                })
            },
            Flags = CoreFieldFlags.ParallelExecutable | CoreFieldFlags.GlobalIdNodesField
        };

        if (markNodeFieldShareable)
        {
            field.AddDirective(Shareable.Instance, typeInspector);
        }

        if (markNodeFieldInaccessible)
        {
            field.AddDirective(Inaccessible.Instance, typeInspector);
        }

        // In the projection interceptor we want to change the context data on this field
        // after the field is completed. We need at least 1 element on the context data to avoid
        // it being replaced with ReadOnlyFeatureCollection.Default.
        field.TouchFeatures();

        fields.Insert(index, field);
    }
}
