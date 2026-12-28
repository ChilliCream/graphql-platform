using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using HotChocolate.Execution.Processing;
using HotChocolate.Types;
using static HotChocolate.Data.Projections.Expressions.ProjectionExpressionBuilder;

namespace HotChocolate.Data.Projections.Expressions.Handlers;

public class QueryableProjectionListHandler
    : QueryableProjectionHandlerBase
{
    public override bool CanHandle(Selection selection) =>
        CanProjectMember(selection)
        && (selection.IsList || selection.IsMemberIsList());

    public override QueryableProjectionContext OnBeforeEnter(
        QueryableProjectionContext context,
        Selection selection)
    {
        var field = selection.Field;
        if (field.Member is PropertyInfo { CanWrite: true } propertyInfo
            && !QueryableProjectionJsonbDetector.IsJsonbMappedProperty(context, propertyInfo))
        {
            var next = context.GetInstance().Append(field.Member);

            context.PushInstance(next);
        }

        return context;
    }

    public override bool TryHandleEnter(
        QueryableProjectionContext context,
        Selection selection,
        [NotNullWhen(true)] out ISelectionVisitorAction? action)
    {
        var field = selection.Field;

        if (field.Member is not PropertyInfo { CanWrite: true } propertyInfo)
        {
            action = SelectionVisitor.Skip;

            return true;
        }

        if (QueryableProjectionJsonbDetector.IsJsonbMappedProperty(context, propertyInfo))
        {
            action = SelectionVisitor.SkipAndLeave;

            return true;
        }

        var type = field.Type;

        var clrType = type.IsListType()
            ? type.ElementType().ToRuntimeType()
            : type.ToRuntimeType();

        // We add a new scope for the sub selection. This allows a new member initialization
        context.AddScope(clrType);

        action = SelectionVisitor.Continue;

        return true;
    }

    public override bool TryHandleLeave(
        QueryableProjectionContext context,
        Selection selection,
        [NotNullWhen(true)] out ISelectionVisitorAction? action)
    {
        var field = selection.Field;

        if (field.Member is not PropertyInfo propertyInfo)
        {
            action = null;

            return false;
        }

        if (QueryableProjectionJsonbDetector.IsJsonbMappedProperty(context, propertyInfo))
        {
            if (context.Scopes.Count > 0
                && context.Scopes.Peek() is QueryableProjectionScope closure)
            {
                var instance = closure.Instance.Peek();

                closure.Level
                    .Peek()
                    .Enqueue(Expression.Bind(propertyInfo, Expression.Property(instance, propertyInfo)));

                action = SelectionVisitor.Continue;

                return true;
            }

            action = SelectionVisitor.Skip;

            return true;
        }

        var scope = context.PopScope();

        if (scope is not QueryableProjectionScope queryableScope
            || !context.TryGetQueryableScope(out var parentScope))
        {
            action = null;

            return false;
        }

        // in case the projection is empty we do not project. This can happen if the
        // field handler below skips fields
        if (!queryableScope.HasAbstractTypes()
            && (queryableScope.Level.Count == 0 || queryableScope.Level.Peek().Count == 0))
        {
            // No member is projected for this list, so the instance pushed in OnBeforeEnter
            // is popped here to keep the instance stack aligned with the parent scope,
            // mirroring the pop the non-empty path performs below via CreateSelection.
            context.PopInstance();

            action = SelectionVisitor.Continue;

            return true;
        }

        var type = field.Member.GetReturnType();

        var select = queryableScope.CreateSelection(context.PopInstance(), type);

        // LINQ to Objects enumerates the collection as it is, and a collection that is null
        // would throw. The projected member is null in that case, like the source member.
        if (context.IsLinqToObjects && !type.IsValueType && field.Member is PropertyInfo property)
        {
            var collection = Expression.Property(context.GetInstance(), property);
            select = Expression.Condition(NotNull(collection), select, Expression.Default(type), type);
        }

        parentScope.Level.Peek().Enqueue(Expression.Bind(field.Member, select));

        action = SelectionVisitor.Continue;

        return true;
    }

    public static QueryableProjectionListHandler Create(ProjectionProviderContext _) => new();
}
