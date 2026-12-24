namespace Foam;

public sealed partial class StepRuntime
{
    internal ValueTask<Result<TValues>> ExecuteValidateAsync<TRoot, TValues>(
        ValidateNode<TRoot, TValues> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => root.KeepAmbient(ValidateAsync(node, root, scope, context));

    private static async ValueTask<Result<TValues>> ValidateAsync<TRoot, TValues>(
        ValidateNode<TRoot, TValues> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        var state = new ValidationState<TValues>();
        foreach (var branch in node.Branches)
        {
            await branch.RunAsync(root, scope, context, state).ConfigureAwait(false);
        }

        return state.Errors.HasErrors ? state.Errors.ToFailure() : Flow.Ok(state.Values);
    }

    internal ValueTask ExecuteValidateBranchAsync<TRoot, TValues, T>(
        ValidateBranch<TRoot, TValues, T> branch,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context,
        ValidationState<TValues> state)
        => root.KeepAmbient(ValidateBranchAsync(branch, root, scope, context, state));

    private static async ValueTask ValidateBranchAsync<TRoot, TValues, T>(
        ValidateBranch<TRoot, TValues, T> branch,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context,
        ValidationState<TValues> state)
    {
        var result = await context.Runtime.WalkAsync(branch.Body, root, scope, context).ConfigureAwait(false);
        if (result.IsOk)
        {
            branch.Set(ref state.Values, result.Value);
        }
        else
        {
            state.Errors.Add(result.Error);
        }
    }

    // The values and errors of an asynchronous walk; a ref cannot cross an await.
    internal sealed class ValidationState<TValues>
    {
        public TValues Values = default!;
        public ValidationErrors Errors;
    }
}
