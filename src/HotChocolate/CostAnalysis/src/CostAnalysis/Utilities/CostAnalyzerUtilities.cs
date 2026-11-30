using HotChocolate.CostAnalysis.Types;
using HotChocolate.Execution;
using HotChocolate.Execution.Processing;
using HotChocolate.Features;
using HotChocolate.Language;
using HotChocolate.Language.Visitors;
using HotChocolate.Types;
using HotChocolate.Validation;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.CostAnalysis.Utilities;

internal static class CostAnalyzerUtilities
{
    public static void ValidateRequireOneSlicingArgument(
        Schema schema,
        OperationDefinitionNode normalizedOperation,
        DocumentNode normalizedDocument,
        DocumentNode sourceDocument,
        OperationDocumentId documentId,
        IFeatureCollection features,
        ObjectPool<DocumentValidatorContext> contextPool)
    {
        var validatorContext = contextPool.Get();

        try
        {
            validatorContext.Initialize(
                schema,
                documentId,
                normalizedDocument,
                maxAllowedErrors: 1,
                maxLocationsPerError: 5,
                maxAllowedFragmentVisits: 1_000,
                features);

            var sourceOperation = sourceDocument.GetOperation(normalizedOperation.Name?.Value);
            var sourceFields = SourceFieldIndex.Create(schema, sourceDocument, sourceOperation);
            new RequireOneSlicingArgumentVisitor(sourceFields).Visit(normalizedOperation, validatorContext);
        }
        finally
        {
            validatorContext.Clear();
            contextPool.Return(validatorContext);
        }
    }

    public static void ValidateRequireOneSlicingArgument(
        this ListSizeDirective? listSizeDirective,
        FieldNode node,
        FieldNode sourceNode,
        IList<ISyntaxNode> path)
    {
        if (listSizeDirective?.RequireOneSlicingArgument ?? false)
        {
            var argumentCount = 0;
            var variableCount = 0;

            foreach (var argumentNode in node.Arguments)
            {
                if (listSizeDirective.SlicingArguments.Contains(argumentNode.Name.Value))
                {
                    if (argumentNode.Value.Kind == SyntaxKind.NullValue)
                    {
                        continue;
                    }

                    argumentCount++;

                    if (argumentNode.Value.Kind == SyntaxKind.Variable)
                    {
                        variableCount++;
                    }
                }
            }

            if (argumentCount > 0
                && argumentCount == variableCount
                && argumentCount <= listSizeDirective.SlicingArguments.Length)
            {
                return;
            }

            if (argumentCount != 1)
            {
                throw ThrowHelper.ExactlyOneSlicingArgMustBeDefined(sourceNode, path);
            }
        }
    }

    private sealed class RequireOneSlicingArgumentVisitor(SourceFieldIndex sourceFields)
        : TypeDocumentValidatorVisitor
    {
        private readonly Stack<(ListSizeDirective? Directive, FieldNode Source, int ResponsePathId)>
            _fields = [];

        protected override ISyntaxVisitorAction Enter(
            FieldNode node,
            DocumentValidatorContext context)
        {
            if (context.Types.TryPeek(out var type)
                && type.NamedType() is IComplexTypeDefinition declaringType
                && declaringType.Fields.TryGetField(node.Name.Value, out var field))
            {
                var listSizeDirective = field.Directives.FirstOrDefaultValue<ListSizeDirective>();
                var parentPathId = _fields.TryPeek(out var parent)
                    ? parent.ResponsePathId
                    : SourceFieldIndex.RootPathId;
                var sourceNode =
                    sourceFields.Find(
                        node,
                        declaringType.Name,
                        parentPathId,
                        out var responsePathId)
                    ?? node;

                if (node.SelectionSet is null)
                {
                    listSizeDirective.ValidateRequireOneSlicingArgument(node, sourceNode, context.Path);
                    return Skip;
                }

                _fields.Push((listSizeDirective, sourceNode, responsePathId));
                context.OutputFields.Push(field);
                context.Types.Push(field.Type);
                return Continue;
            }

            context.UnexpectedErrorsDetected = true;
            return Skip;
        }

        protected override ISyntaxVisitorAction Leave(
            FieldNode node,
            DocumentValidatorContext context)
        {
            var (listSizeDirective, sourceNode, _) = _fields.Pop();
            listSizeDirective.ValidateRequireOneSlicingArgument(node, sourceNode, context.Path);
            context.OutputFields.Pop();
            context.Types.Pop();
            return Continue;
        }
    }

    /// <summary>
    /// Maps the fields of the normalized operation to the field nodes of the source document,
    /// which carry the locations that errors report. Fields are keyed by response path ID:
    /// <see cref="RootPathId"/> for the operation, and the next free ID for each distinct pair
    /// of parent path ID and response name.
    /// </summary>
    private sealed class SourceFieldIndex
    {
        public const int RootPathId = 0;
        private const int UnknownPathId = -1;

        private readonly Dictionary<(int ParentPathId, string ResponseName), int>
            _responsePathIds = [];
        private readonly Dictionary<FieldKey, FieldNode> _fields = [];
        private readonly Dictionary<FallbackFieldKey, FieldNode> _fallbackFields = [];

        private SourceFieldIndex()
        {
        }

        public static SourceFieldIndex Create(
            Schema schema,
            DocumentNode document,
            OperationDefinitionNode operation)
        {
            var index = new SourceFieldIndex();
            var fragments = document.GetFragments();

            if (schema.TryGetOperationType(operation.Operation, out var rootType))
            {
                index.IndexSelectionSet(
                    schema,
                    fragments,
                    operation.SelectionSet,
                    rootType,
                    RootPathId,
                    [],
                    []);
            }

            return index;
        }

        public FieldNode? Find(
            FieldNode field,
            string declaringTypeName,
            int parentPathId,
            out int responsePathId)
        {
            if (!_responsePathIds.TryGetValue(
                (parentPathId, GetResponseName(field)),
                out responsePathId))
            {
                responsePathId = UnknownPathId;
                return null;
            }

            var key = new FieldKey(responsePathId, declaringTypeName, field.Name.Value);

            if (_fields.TryGetValue(key, out var sourceField))
            {
                return sourceField;
            }

            _fallbackFields.TryGetValue(
                new FallbackFieldKey(responsePathId, field.Name.Value),
                out sourceField);
            return sourceField;
        }

        private void IndexSelectionSet(
            Schema schema,
            IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
            SelectionSetNode selectionSet,
            IComplexTypeDefinition declaringType,
            int parentPathId,
            HashSet<string> activeFragments,
            HashSet<(int ParentPathId, string FragmentName)> indexedFragments)
        {
            foreach (var selection in selectionSet.Selections)
            {
                switch (selection)
                {
                    case FieldNode field:
                        var responsePathId = GetOrAddResponsePathId(parentPathId, field);
                        _fields.TryAdd(
                            new FieldKey(responsePathId, declaringType.Name, field.Name.Value),
                            field);
                        _fallbackFields.TryAdd(
                            new FallbackFieldKey(responsePathId, field.Name.Value),
                            field);

                        if (field.SelectionSet is not null
                            && declaringType.Fields.TryGetField(field.Name.Value, out var fieldDefinition)
                            && fieldDefinition.Type.NamedType() is IComplexTypeDefinition childType)
                        {
                            IndexSelectionSet(
                                schema,
                                fragments,
                                field.SelectionSet,
                                childType,
                                responsePathId,
                                activeFragments,
                                indexedFragments);
                        }
                        break;

                    case InlineFragmentNode inlineFragment:
                        var inlineType = ResolveType(schema, inlineFragment.TypeCondition, declaringType);
                        IndexSelectionSet(
                            schema,
                            fragments,
                            inlineFragment.SelectionSet,
                            inlineType,
                            parentPathId,
                            activeFragments,
                            indexedFragments);
                        break;

                    case FragmentSpreadNode spread
                        when fragments.TryGetValue(spread.Name.Value, out var fragment)
                            && activeFragments.Add(fragment.Name.Value):
                        // A fragment indexes the same fields under the same response path wherever
                        // it is spread, so indexing it there again cannot add an entry. Indexing it
                        // once per path keeps the work proportional to the index.
                        if (indexedFragments.Add((parentPathId, fragment.Name.Value)))
                        {
                            var fragmentType = ResolveType(schema, fragment.TypeCondition, declaringType);
                            IndexSelectionSet(
                                schema,
                                fragments,
                                fragment.SelectionSet,
                                fragmentType,
                                parentPathId,
                                activeFragments,
                                indexedFragments);
                        }

                        activeFragments.Remove(fragment.Name.Value);
                        break;
                }
            }
        }

        private static IComplexTypeDefinition ResolveType(
            Schema schema,
            NamedTypeNode? typeCondition,
            IComplexTypeDefinition fallback)
        {
            if (typeCondition is not null
                && schema.Types.TryGetType<IComplexTypeDefinition>(typeCondition.Name.Value, out var type))
            {
                return type;
            }

            return fallback;
        }

        private int GetOrAddResponsePathId(int parentPathId, FieldNode field)
        {
            var key = (parentPathId, GetResponseName(field));

            if (!_responsePathIds.TryGetValue(key, out var responsePathId))
            {
                responsePathId = _responsePathIds.Count + 1;
                _responsePathIds.Add(key, responsePathId);
            }

            return responsePathId;
        }

        private static string GetResponseName(FieldNode field)
            => field.Alias?.Value ?? field.Name.Value;

        private readonly record struct FieldKey(
            int ResponsePathId,
            string DeclaringTypeName,
            string FieldName);

        private readonly record struct FallbackFieldKey(int ResponsePathId, string FieldName);
    }
}
