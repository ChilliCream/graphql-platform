namespace HotChocolate;

public static class ErrorCodes
{
    public static class Analyzers
    {
        public const string KeyParameterMissing = "HC0074";
        public const string MethodAccessModifierInvalid = "HC0075";
        public const string ObjectTypePartialKeywordMissing = "HC0080";
        public const string ObjectTypeStaticKeywordMissing = "HC0081";
        public const string TooManyNodeResolverArguments = "HC0083";
        public const string InvalidNodeResolverArgumentName = "HC0084";
        public const string RootTypePartialKeywordMissing = "HC0091";
        public const string NodeResolverIdAttributeNotAllowed = "HC0092";
        public const string NodeResolverMustBePublic = "HC0093";
        public const string BindMemberNotFound = "HC0094";
        public const string BindMemberTypeMismatch = "HC0095";
        public const string ExtendObjectTypeShouldBeUpgraded = "HC0096";
        public const string ParentAttributeTypeMismatch = "HC0097";
        public const string ParentMethodTypeMismatch = "HC0098";
        public const string QueryContextWithUseProjection = "HC0099";
        public const string DataAttributeOrder = "HC0100";
        public const string QueryContextConnectionMismatch = "HC0101";
        public const string ShareableOnInterfaceType = "HC0102";
        public const string ShareableScopedOnMember = "HC0103";
        public const string NodeResolverIdParameter = "HC0104";
        public const string IdAttributeOnRecordParameter = "HC0105";
        public const string WrongAuthorizeAttribute = "HC0106";

        // This legacy analyzer code shares HC0107 with Validation.BudgetExceeded and must not be renumbered.
        public const string InterfaceTypePartialKeywordMissing = "HC0107";

        public const string ConnectionNameDuplicate = "HC0108";
        public const string ConnectionNameFormatIsInvalid = "HC0109";
        public const string ConnectionSingleGenericTypeArgument = "HC0110";
        public const string DataLoaderCannotBeGeneric = "HC0111";
        public const string InterfaceTypeStaticKeywordMissing = "HC0112";
        public const string LookupReturnsNonNullableType = "HC0113";
        public const string LookupReturnsListType = "HC0114";
        public const string DataLoaderTypeInvalid = "HC0122";
        public const string DataLoaderKeyParameterInvalid = "HC0123";
        public const string DataLoaderReturnTypeInvalid = "HC0124";
        public const string DataLoaderMultipleAttributes = "HC0125";
        public const string DataLoaderDuplicateType = "HC0126";
        public const string DataLoaderMissingInterfaceImplementation = "HC0127";
        public const string DataLoaderPublicInterfaceAccessModifier = "HC0128";
        public const string DataLoaderParameterModifierInvalid = "HC0129";
        public const string DataLoaderKeyedServiceAttributeConflict = "HC0130";
        public const string DataLoaderKeyedServiceAttributeIgnored = "HC0131";
        public const string DataLoaderKeyedServiceOnConstructorParameter = "HC0132";
        public const string DataLoaderKeyedServiceKeyNotDeterminable = "HC0133";
        public const string TypeClassNested = "HC0146";
    }

    public static class Authentication
    {
        public const string NotAuthorized = "AUTH_NOT_AUTHORIZED";
        public const string NotAuthenticated = "AUTH_NOT_AUTHENTICATED";
        public const string NoDefaultPolicy = "AUTH_NO_DEFAULT_POLICY";
        public const string PolicyNotFound = "AUTH_POLICY_NOT_FOUND";
    }

    public static class Types
    {
        public const string ReservedTypeName = "HC0061";
    }

    public static class Execution
    {
        public const string CannotSerialize = "EXEC_BATCH_VAR_SERIALIZE";
        public const string CannotSerializeLeafValue = "EXEC_INVALID_LEAF_VALUE";
        public const string CannotResolveAbstractType = "EXEC_UNABLE_TO_RESOLVE_ABSTRACT_TYPE";
        public const string ListTypeNotSupported = "EXEC_LIST_TYPE_NOT_SUPPORTED";
        public const string AutoMapVarError = "EXEC_BATCH_AUTO_MAP_VAR_TYPE";

        /// <summary>
        /// The request exceeded the configured timeout.
        /// </summary>
        public const string Timeout = "HC0045";

        /// <summary>
        /// The request was canceled
        /// </summary>
        public const string Canceled = "HC0049";

        /// <summary>
        /// The operation complexity was exceeded.
        /// </summary>
        public const string CostExceeded = "HC0047";

        /// <summary>
        /// The analyzer needs a documentId, operationId, document and coerced variables.
        /// </summary>
        public const string CostStateInvalid = "HC0048";

        /// <summary>
        /// One slicing argument is required
        /// </summary>
        public const string OneSlicingArgumentRequired = "HC0082";

        /// <summary>
        /// A request cost option override set <c>MaxResponseSize</c>, but the schema
        /// does not enable the response-size analysis.
        /// </summary>
        public const string ResponseSizeAnalysisNotEnabled = "HC0062";

        public const string NonNullViolation = "HC0018";
        public const string MustBeInputType = "HC0017";
        public const string InvalidType = "HC0016";
        public const string OperationDocumentNotFound = "HC0015";
        public const string OperationDocumentHashNotFound = "HCXXXX";

        /// <summary>
        /// A persisted operation was not found when using the active persisted operation pipeline.
        /// </summary>
        public const string PersistedOperationNotFound = "HC0020";

        /// <summary>
        /// Only persisted operations are allowed.
        /// </summary>
        public const string OnlyPersistedOperationsAllowed = "HC0067";

        public const string TaskProcessingError = "HC0008";
        public const string SyntaxError = "HC0014";
        public const string CannotCreateRootValue = "HC0019";

        /// <summary>
        /// Cannot cast the parent type to the resolver requested type.
        /// </summary>
        public const string CannotCastParent = "HC0053";

        /// <summary>
        /// The OneOf Input Objects <c>{0}</c> require that exactly one field must be supplied and that
        /// field must not be <c>null</c>. OneOf Input Objects are a special variant of Input Objects
        /// where the type system asserts that exactly one of the fields must be set and non-null.
        /// </summary>
        public const string OneOfNoFieldSet = "HC0054";

        /// <summary>
        /// More than one field of the OneOf Input Object <c>{0}</c> is set. OneOf Input Objects
        /// are a special variant of Input Objects where the type system asserts that exactly
        /// one of the fields must be set and non-null.
        /// </summary>
        public const string OneOfMoreThanOneFieldSet = "HC0055";

        /// <summary>
        /// <c>null</c> was set to the field <c>{0}</c> of the OneOf Input Object <c>{1}</c>. OneOf Input Objects
        /// are a special variant of Input Objects where the type system asserts that exactly
        /// one of the fields must be set and non-null.
        /// </summary>
        public const string OneOfFieldIsNull = "HC0056";

        /// <summary>
        /// Value for OneOf field {field.FieldName} must be non-null.
        /// </summary>
        public const string OneOfFieldMustBeNonNull = "HC0057";

        /// <summary>
        /// The repeated variable references of an argument exceed the maximum allowed number of
        /// value nodes.
        /// </summary>
        public const string MaxRepeatedVariableNodesOverflow = "HC0144";

        /// <summary>
        /// The request tried to fetch to many nodes at once.
        /// </summary>
        public const string FetchedToManyNodesAtOnce = "HC0076";

        /// <summary>
        /// The request tried to resolve more entity representations than allowed.
        /// </summary>
        public const string TooManyRepresentations = "HC0140";

        /// <summary>
        /// The type name encoded in a node ID does not match the expected type name.
        /// </summary>
        public const string NodeIdTypeMismatch = "HC0145";
    }

    /// <summary>
    /// The server error codes.
    /// </summary>
    public static class Server
    {
        public const string RequestInvalid = "HC0009";
        public const string MaxRequestSize = "HC0010";
        public const string SyntaxError = "HC0011";
        public const string UnexpectedRequestParserError = "HC0012";
        public const string QueryAndIdMissing = "HC0013";

        /// <summary>
        /// The multipart form could not be read.
        /// </summary>
        public const string MultiPartInvalidForm = "HC0033";

        /// <summary>
        /// No 'operations' specified.
        /// </summary>
        public const string MultiPartNoOperationsSpecified = "HC0034";

        /// <summary>
        /// Misordered multipart fields; 'map' should follow 'operations'.
        /// </summary>
        public const string MultiPartFieldsMisordered = "HC0035";

        /// <summary>
        /// No object paths specified for a key in the 'map'.
        /// </summary>
        public const string MultiPartNoObjectPath = "HC0037";

        /// <summary>
        /// A key is referring to a file that was not provided.
        /// </summary>
        public const string MultiPartFileMissing = "HC0038";

        /// <summary>
        /// The variable path is referring to a variable that does not exist.
        /// </summary>
        public const string MultiPartVariableNotFound = "HC0039";

        /// <summary>
        /// No object paths specified for key in 'map'.
        /// </summary>
        public const string MultiPartVariableStructureInvalid = "HC0040";

        /// <summary>
        /// Invalid variable path in <c>map</c>.
        /// </summary>
        public const string MultiPartInvalidPath = "HC0041";

        /// <summary>
        /// The variable path must start with <c>variables</c>.
        /// </summary>
        public const string MultiPartPathMustStartWithVariable = "HC0042";

        /// <summary>
        /// Invalid JSON in the <c>map</c> multipart field; Expected type of
        /// <see cref="Dictionary{TKey,TValue}" />.
        /// </summary>
        public const string MultiPartInvalidMapJson = "HC0043";

        /// <summary>
        /// No <c>map</c> specified.
        /// </summary>
        public const string MultiPartMapNotSpecified = "HC0044";

        /// <summary>
        /// The type parameter is empty.
        /// </summary>
        public const string TypeParameterIsEmpty = "HC0058";

        /// <summary>
        /// Invalid type name when requesting the SDL.
        /// </summary>
        public const string InvalidTypeName = "HC0059";

        /// <summary>
        /// The requested type does not exist.
        /// </summary>
        public const string TypeDoesNotExist = "HC0060";

        /// <summary>
        /// The request did not specify any supported accept media type.
        /// </summary>
        public const string NoSupportedAcceptMediaType = "HC0063";

        /// <summary>
        /// The request did not specify any supported accept media type.
        /// </summary>
        public const string InvalidAcceptHeaderValue = "HC0064";

        /// <summary>
        /// Multi-part requests must include a GraphQL preflight header.
        /// </summary>
        public const string MultiPartPreflightRequired = "HC0077";

        /// <summary>
        /// A multipart file upload variable location held a non-null value while
        /// null values are enforced.
        /// </summary>
        public const string MultiPartFileVariableValueNotNull = "HC0115";

        /// <summary>
        /// The requested GraphQL specification edition is not supported.
        /// </summary>
        public const string InvalidSpecVersion = "HC0134";

        /// <summary>
        /// A section of a multipart request exceeds its maximum size.
        /// </summary>
        public const string MultiPartSectionTooLarge = "HC0135";

        /// <summary>
        /// The request body exceeds the maximum size the server accepts.
        /// </summary>
        public const string RequestBodyTooLarge = "HC0136";

        /// <summary>
        /// The variable paths in <c>map</c> mix paths that start with an operation index
        /// and paths that start with <c>variables</c>.
        /// </summary>
        public const string MultiPartMixedOperationIndexPaths = "HC0141";

        /// <summary>
        /// A variable path in the <c>map</c> of a batched request does not start
        /// with an operation index.
        /// </summary>
        public const string MultiPartMissingOperationIndex = "HC0142";
    }

    public static class Schema
    {
        public const string NoEnumValues = "TS_NO_ENUM_VALUES";
        public const string MissingType = "TS_MISSING_TYPE";
        public const string NoResolver = "TS_NO_FIELD_RESOLVER";
        public const string UnresolvedTypes = "TS_UNRESOLVED_TYPES";
        public const string NoName = "TS_NO_NAME_DEFINED";
        public const string NoFieldType = "TS_NO_FIELD_TYPE";
        public const string InvalidArgument = "TS_INVALID_ARG";
        public const string InterfaceNotImplemented = "SCHEMA_INTERFACE_NO_IMPL";
        public const string DuplicateTypeName = "HC0065";
        public const string DuplicateMutationErrorTypeName = "HC0066";
        public const string DuplicateFieldNames = "HC0121";

        /// <summary>
        /// The middleware order of a field pipeline is incorrect.
        /// </summary>
        public const string MiddlewareOrderInvalid = "HC0050";

        /// <summary>
        /// Type system members are not supported as runtime types.
        /// </summary>
        public const string NoSchemaTypesAllowedAsRuntimeType = "HC0073";

        /// <summary>
        /// An object type implementing the node interface does not provide a node resolver.
        /// </summary>
        public const string NodeResolverMissing = "HC0068";

        /// <summary>
        /// A mutation payload type must be an object type.
        /// </summary>
        public const string MutationPayloadMustBeObject = "HC0069";

        /// <summary>
        /// The schema building directive <c>@mutation</c>
        /// can only be applied on object fields.
        /// </summary>
        public const string MutationConventionDirectiveWrongLocation = "HC0070";

        /// <summary>
        /// A schema building directive had an argument with an unexpected value.
        /// </summary>
        public const string DirectiveArgumentUnexpectedValue = "HC0071";

        /// <summary>
        /// The specified directive argument does not exist.
        /// </summary>
        public const string UnknownDirectiveArgument = "HC0072";

        /// <summary>
        /// A directive extension targets a directive that is not defined.
        /// </summary>
        public const string DirectiveExtensionUnknownTarget = "HC0116";

        /// <summary>
        /// A mutation field must return a value.
        /// </summary>
        public const string MutationMustReturnValue = "HC0089";
    }

    public static class Scalars
    {
        /// <summary>
        /// The runtime type is not supported by the scalars ParseValue method.
        /// </summary>
        public const string InvalidRuntimeType = "HC0001";

        /// <summary>
        /// Either the syntax node is invalid when parsing the literal or the syntax
        /// node value has an invalid format.
        /// </summary>
        public const string InvalidSyntaxFormat = "HC0002";
    }

    public static class Filtering
    {
        public const string FilterObjectType = "FILTER_OBJECT_TYPE";
        public const string FilterFieldDescriptorType = "FILTER_FIELD_DESCRIPTOR_TYPE";
    }

    public static class Spatial
    {
        /// <summary>
        /// The coordinate reference system is not supported by this server
        /// </summary>
        public const string UnknownCrs = "HC0029";

        /// <summary>
        /// Coordinates with M values cannot be reprojected
        /// </summary>
        public const string CoordinateMNotSupported = "HC0030";
    }

    public static class Data
    {
        public const string NonNullError = "HC0026";
        public const string ListNotSupported = "HC0021";
        public const string MoreThanOneElement = "HC0022";
        public const string FilteringProjectionFailed = "HC0023";
        public const string SortingProjectionFailed = "HC0024";
        public const string NoPaginationProviderFound = "HC0025";
        public const string MaxFilterOperationsExceeded = "HC0117";
        public const string MaxListOperationDepthExceeded = "HC0147";

        /// <summary>
        /// Type does not contain a valid node field. Only <c>items</c> and <c>nodes</c> are supported
        /// </summary>
        public const string NodeFieldWasNotFound = "HC0028";
    }

    /// <summary>
    /// Error codes relating to the document validation.
    /// </summary>
    public static class Validation
    {
        /// <summary>
        /// The introspection is not allowed for the current request
        /// </summary>
        public const string IntrospectionNotAllowed = "HC0046";

        /// <summary>
        /// The maximum allowed introspection depth was exceeded.
        /// </summary>
        public const string MaxIntrospectionDepthOverflow = "HC0086";

        /// <summary>
        /// The maximum allowed coordinate cycle depth was exceeded.
        /// </summary>
        public const string MaxCoordinateCycleDepthOverflow = "HC0087";

        /// <summary>
        /// The field merge validation budget was exhausted.
        /// </summary>
        public const string BudgetExceeded = "HC0107";

        /// <summary>
        /// The selected field does not exist on the type it was selected on.
        /// </summary>
        public const string FieldDoesNotExist = "HC0118";

        /// <summary>
        /// The type condition of a fragment refers to a type that does not exist.
        /// </summary>
        public const string FragmentTypeConditionUnknown = "HC0119";

        /// <summary>
        /// A fragment spread refers to a fragment that is not defined in the document.
        /// </summary>
        public const string FragmentDoesNotExist = "HC0120";

        /// <summary>
        /// The maximum allowed fragment visits were exceeded.
        /// </summary>
        public const string MaxFragmentVisitsOverflow = "HC0137";

        /// <summary>
        /// The maximum allowed selection set depth was exceeded.
        /// </summary>
        public const string MaxSelectionSetDepthOverflow = "HC0138";

        /// <summary>
        /// The maximum allowed number of selections was exceeded.
        /// </summary>
        public const string MaxSelectionCountOverflow = "HC0139";

        /// <summary>
        /// The maximum allowed number of repeated fragment nodes was exceeded.
        /// </summary>
        public const string MaxRepeatedFragmentNodesOverflow = "HC0143";
    }

    /// <summary>
    /// Error codes related to paging components
    /// </summary>
    public static class Paging
    {
        /// <summary>
        /// Unable to infer the element type from the current resolver.
        /// This often happens if the resolver is not an iterable type like
        /// IEnumerable, IQueryable, IList etc. Ensure that you either
        /// explicitly specify the element type or that the return type of your resolver
        /// is an iterable type.
        /// </summary>
        public const string NodeTypeUnknown = "HC0031";

        /// <summary>
        /// The element schema type for pagination must be a valid GraphQL output type
        /// (ObjectType, InterfaceType, UnionType, EnumType, ScalarType).
        /// </summary>
        public const string SchemaTypeInvalid = "HC0032";

        /// <summary>
        /// The maximum allowed items per page were exceeded.
        /// </summary>
        public const string MaxPaginationItems = "HC0051";

        /// <summary>
        /// You must provide a <c>first</c> or <c>last</c> value to properly paginate the connection.
        /// </summary>
        public const string NoPagingBoundaries = "HC0052";

        /// <summary>
        /// You must provide a <c>first</c> value to properly paginate the connection.
        /// </summary>
        public const string FirstValueNotSet = "HC0090";

        /// <summary>
        /// The requested number of values per page must be at least 0.
        /// </summary>
        public const string MinPaginationItems = "HC0079";

        /// <summary>
        /// The cursor format is invalid.
        /// </summary>
        public const string InvalidCursor = "HC0078";
    }
}
