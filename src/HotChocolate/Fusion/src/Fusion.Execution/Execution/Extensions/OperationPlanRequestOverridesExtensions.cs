using HotChocolate.Fusion.Execution;

namespace HotChocolate.Execution;

/// <summary>
/// Provides extension methods to configure per-request operation plan overrides.
/// </summary>
public static class OperationPlanRequestOverridesExtensions
{
    /// <summary>
    /// Allows the current request to retrieve the operation plan when the
    /// <c>Fusion-Operation-Plan</c> header is set, regardless of the schema-level
    /// <see cref="FusionRequestOptions.AllowOperationPlanRequests"/> setting.
    /// </summary>
    /// <param name="builder">
    /// The operation request builder.
    /// </param>
    /// <returns>
    /// Returns the operation request builder.
    /// </returns>
    public static OperationRequestBuilder AllowOperationPlanRequest(
        this OperationRequestBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = builder.Features.Get<OperationPlanRequestOverrides>();

        if (options is null)
        {
            options = new OperationPlanRequestOverrides(IsAllowed: true);
        }
        else
        {
            options = options with { IsAllowed = true };
        }

        builder.Features.Set(options);
        return builder;
    }
}
