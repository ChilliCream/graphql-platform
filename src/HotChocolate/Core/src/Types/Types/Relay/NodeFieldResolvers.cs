using System.Buffers;
using System.Runtime.CompilerServices;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Utilities;
using static HotChocolate.Types.Relay.NodeConstants;
using static HotChocolate.WellKnownContextData;

namespace HotChocolate.Types.Relay;

/// <summary>
/// This helper class contains the resolvers for the node and nodes fields.
/// </summary>
internal static class NodeFieldResolvers
{
    private static readonly Task<object?> s_nullTask = Task.FromResult<object?>(null);

    /// <summary>
    /// This is the resolver of the node field.
    /// </summary>
    public static async ValueTask ResolveSingleNodeAsync(
        IMiddlewareContext context,
        INodeIdSerializer serializer)
    {
        var nodeId = context.ArgumentLiteral<StringValueNode>(Id);
        var deserializedId = serializer.Parse(nodeId.Value, Unsafe.As<Schema>(context.Schema));
        var typeName = deserializedId.TypeName;

        // if the type has a registered node resolver, we will execute it.
        if (context.Schema.Types.TryGetType<ObjectType>(typeName, out var type)
            && type.Features.Get<NodeTypeFeature>() is { NodeResolver: not null } feature)
        {
            var typeConverter = context.Service<ITypeConverter>();
            SetLocalContext(context, nodeId, deserializedId, type);
            TryReplaceArguments(context, feature.NodeResolver, Id, nodeId);
            await feature.NodeResolver.Pipeline.Invoke(context).ConfigureAwait(false);
            context.Result = CoerceResult(context.Result, type, typeConverter);
        }
        else
        {
            context.ReportError(ErrorHelper.Relay_NoNodeResolver(typeName, context.Path));
            context.Result = null;
        }
    }

    /// <summary>
    /// This is the resolver of the <c>nodes</c> field.
    /// </summary>
    public static async ValueTask ResolveManyNodeAsync(
        IMiddlewareContext context,
        INodeIdSerializer serializer,
        int maxAllowedNodes)
    {
        var schema = context.Schema;

        if (context.ArgumentKind(Ids) == ValueKind.List)
        {
            var list = context.ArgumentLiteral<ListValueNode>(Ids);

            if (list.Items.Count > maxAllowedNodes)
            {
                context.ReportError(
                    ErrorHelper.FetchedToManyNodesAtOnce(
                        context.Path,
                        maxAllowedNodes,
                        list.Items.Count));
                return;
            }

            var tasks = ArrayPool<Task<object?>>.Shared.Rent(list.Items.Count);
            var results = new object?[list.Items.Count];
            var ct = context.RequestAborted;
            var typeConverter = context.Service<ITypeConverter>();
            var started = 0;

            try
            {
                for (var i = 0; i < list.Items.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();

                    var nodeId = (StringValueNode)list.Items[i];
                    var deserializedId = serializer.Parse(nodeId.Value, Unsafe.As<Schema>(context.Schema));
                    var typeName = deserializedId.TypeName;

                    // if the type has a registered node resolver, we will execute it.
                    if (schema.Types.TryGetType<ObjectType>(typeName, out var type)
                        && type.Features.Get<NodeTypeFeature>() is { NodeResolver: not null } feature)
                    {
                        var nodeContext = context.Clone();
                        SetLocalContext(nodeContext, nodeId, deserializedId, type);
                        TryReplaceArguments(nodeContext, feature.NodeResolver, Ids, nodeId);
                        tasks[i] = ExecutePipelineAsync(nodeContext, type, feature.NodeResolver, typeConverter);
                    }
                    else
                    {
                        tasks[i] = s_nullTask;

                        context.ReportError(ErrorHelper.Relay_NoNodeResolver(typeName, context.Path));
                    }

                    started++;
                }

                for (var i = 0; i < list.Items.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();

                    var task = tasks[i];

                    if (task.IsCompleted)
                    {
                        if (task.Exception is null)
                        {
                            if (task.Result is IError error)
                            {
                                results[i] = null;
                                context.ReportError(error.WithPath(context.Path.Append(i)));
                            }
                            else
                            {
                                results[i] = task.Result;
                            }
                        }
                        else
                        {
                            results[i] = null;
                            ReportError(context, i, task.Exception);
                        }
                    }
                    else
                    {
                        try
                        {
                            results[i] = await task.ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            results[i] = null;
                            ReportError(context, i, ex);
                        }
                    }
                }

                context.Result = results;
            }
            finally
            {
                // wait for all started node resolvers before completing the field.
                for (var i = 0; i < started; i++)
                {
                    await ((Task)tasks[i]).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }

                ArrayPool<Task<object?>>.Shared.Return(tasks, true);
            }
        }
        else
        {
            var results = new object?[1];
            var nodeId = context.ArgumentLiteral<StringValueNode>(Ids);
            var deserializedId = serializer.Parse(nodeId.Value, Unsafe.As<Schema>(context.Schema));
            var typeName = deserializedId.TypeName;

            // if the type has a registered node resolver, we will execute it.
            if (schema.Types.TryGetType<ObjectType>(typeName, out var type)
                && type.Features.Get<NodeTypeFeature>() is { NodeResolver: not null } feature)
            {
                var typeConverter = context.Service<ITypeConverter>();
                var nodeContext = context.Clone();

                SetLocalContext(nodeContext, nodeId, deserializedId, type);
                TryReplaceArguments(nodeContext, feature.NodeResolver, Ids, nodeId);

                var result = await ExecutePipelineAsync(
                        nodeContext,
                        type,
                        feature.NodeResolver,
                        typeConverter)
                    .ConfigureAwait(false);

                if (result is IError error)
                {
                    results[0] = null;
                    context.ReportError(error.WithPath(context.Path.Append(0)));
                }
                else
                {
                    results[0] = result;
                }
            }
            else
            {
                results[0] = null;

                context.ReportError(ErrorHelper.Relay_NoNodeResolver(typeName, context.Path));
            }

            context.Result = results;
        }
        return;

        static async Task<object?> ExecutePipelineAsync(
            IMiddlewareContext nodeResolverContext,
            ObjectType type,
            NodeResolverInfo nodeResolverInfo,
            ITypeConverter typeConverter)
        {
            await nodeResolverInfo.Pipeline.Invoke(nodeResolverContext).ConfigureAwait(false);
            return CoerceResult(nodeResolverContext.Result, type, typeConverter);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetLocalContext(
        IMiddlewareContext context,
        StringValueNode nodeId,
        NodeId deserializedId,
        ObjectType type)
    {
        context.SetLocalState(WellKnownContextData.NodeId, nodeId.Value);
        context.SetLocalState(InternalId, deserializedId.InternalId);
        context.SetLocalState(InternalType, type);
        context.SetLocalState(InternalTypeName, type.Name);
        context.SetLocalState(IdValue, deserializedId);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TryReplaceArguments(
        IMiddlewareContext context,
        NodeResolverInfo nodeResolverInfo,
        string argumentName,
        StringValueNode argumentLiteral)
    {
        if (nodeResolverInfo.Id is not null)
        {
            // If the node resolver is mapped from an actual field resolver,
            // we will create a new argument value since the field resolvers argument could
            // have a different type and argument name.
            var idArg = new ArgumentValue(
                nodeResolverInfo.Id,
                ValueKind.String,
                false,
                false,
                null,
                argumentLiteral);

            // Note that in standard middleware we should restore the original
            // argument after we have invoked the next pipeline element.
            // However, the node field is under our control, and we can guarantee
            // that there is no other middleware involved and allowed,
            // meaning we skip the restore.
            context.ReplaceArgument(argumentName, idArg);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static object? CoerceResult(
        object? result,
        ObjectType type,
        ITypeConverter typeConverter)
    {
        if (result is null || result is IError || type.RuntimeType.IsInstanceOfType(result))
        {
            return result;
        }

        return typeConverter.TryConvert(type.RuntimeType, result, out var converted)
            ? converted
            : result;
    }

    private static void ReportError(IResolverContext context, int item, Exception ex)
        => context.ReportError(ex, error => error.SetPath(context.Path.Append(item)));
}
