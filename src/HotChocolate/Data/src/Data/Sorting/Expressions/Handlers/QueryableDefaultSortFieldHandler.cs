using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using HotChocolate.Configuration;
using HotChocolate.Language;
using HotChocolate.Language.Visitors;

namespace HotChocolate.Data.Sorting.Expressions;

public class QueryableDefaultSortFieldHandler
    : SortFieldHandler<QueryableSortContext, QueryableSortOperation>
{
    public override bool CanHandle(
        ITypeCompletionContext context,
        ISortInputTypeConfiguration typeConfiguration,
        ISortFieldConfiguration fieldConfiguration) =>
        fieldConfiguration.Member is not null || fieldConfiguration.Expression is not null;

    public override bool TryHandleEnter(
        QueryableSortContext context,
        ISortField field,
        ObjectFieldNode node,
        [NotNullWhen(true)] out ISyntaxVisitorAction? action)
    {
        if (node.Value.IsNull())
        {
            context.ReportError(
                ErrorHelper.CreateNonNullError(field, context));

            action = SyntaxVisitor.Skip;
            return true;
        }

        if (field.RuntimeType is null)
        {
            action = null;
            return false;
        }

        if (context.GetInstance() is not QueryableFieldSelector lastFieldSelector)
        {
            throw ThrowHelper.Sorting_InvalidState_ParentIsNoFieldSelector(field);
        }

        var lastSelector = lastFieldSelector.Selector;
        var parentVariable = context.InMemory && lastSelector is not ParameterExpression
            ? Expression.Variable(lastSelector.Type)
            : null;
        var instance = parentVariable ?? lastSelector;

        Expression nextSelector;
        if (field.Metadata is ExpressionSortMetadata { Expression: LambdaExpression expression })
        {
            if (expression.Parameters.Count != 1
                || expression.Parameters[0].Type != context.RuntimeTypes.Peek().Source)
            {
                throw ThrowHelper.QueryableSorting_ExpressionParameterInvalid(
                    field.RuntimeType.Source,
                    field);
            }

            nextSelector = ReplaceVariableExpressionVisitor
                .ReplaceParameter(expression.Body, expression.Parameters[0], instance);
        }
        else
        {
            nextSelector = field.Member switch
            {
                PropertyInfo i => Expression.Property(instance, i),
                MethodInfo i => Expression.Call(instance, i),
                { } i => throw ThrowHelper.QueryableSorting_MemberInvalid(i, field),
                null => throw ThrowHelper.QueryableSorting_NoMemberDeclared(field)
            };
        }

        if (context.InMemory)
        {
            nextSelector = SortExpressionBuilder.IfNullThenDefault(
                instance,
                nextSelector,
                Expression.Default(field.RuntimeType.Source));

            if (parentVariable is not null)
            {
                nextSelector = Expression.Block(
                    [parentVariable],
                    Expression.Assign(parentVariable, lastSelector),
                    nextSelector);
            }
        }

        context.PushInstance(lastFieldSelector.WithSelector(nextSelector));
        context.RuntimeTypes.Push(field.RuntimeType);
        action = SyntaxVisitor.Continue;
        return true;
    }

    public override bool TryHandleLeave(
        QueryableSortContext context,
        ISortField field,
        ObjectFieldNode node,
        [NotNullWhen(true)] out ISyntaxVisitorAction? action)
    {
        if (field.RuntimeType is null)
        {
            action = null;
            return false;
        }

        // Dequeue last
        context.PopInstance();
        context.RuntimeTypes.Pop();

        action = SyntaxVisitor.Continue;
        return true;
    }

    public static QueryableDefaultSortFieldHandler Create(SortProviderContext _) => new();

    internal sealed class ReplaceVariableExpressionVisitor : ExpressionVisitor
    {
        private readonly Expression _replacement;
        private readonly ParameterExpression _parameter;

        public ReplaceVariableExpressionVisitor(
            Expression replacement,
            ParameterExpression parameter)
        {
            _replacement = replacement;
            _parameter = parameter;
        }

        protected override Expression VisitExtension(Expression node) => node.CanReduce ? base.VisitExtension(node) : node;

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node == _parameter)
            {
                return _replacement;
            }
            return base.VisitParameter(node);
        }

        public static Expression ReplaceParameter(
            Expression lambdaBody,
            ParameterExpression parameter,
            Expression replacement)
            => new ReplaceVariableExpressionVisitor(replacement, parameter).Visit(lambdaBody);
    }
}
