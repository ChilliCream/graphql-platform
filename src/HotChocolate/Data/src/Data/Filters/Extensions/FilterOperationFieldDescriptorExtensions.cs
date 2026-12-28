using HotChocolate.Language;
using HotChocolate.Types.Descriptors.Configurations;

namespace HotChocolate.Data.Filters;

/// <summary>
/// Provides cost classification methods for filter operation fields.
/// </summary>
public static class FilterOperationFieldDescriptorExtensions
{
    /// <summary>
    /// Classifies the operation as standard cost. Any previously configured cost,
    /// including explicit cost directives, is replaced and the last configuration call wins.
    /// </summary>
    /// <param name="descriptor">The filter operation field descriptor.</param>
    /// <returns>The filter operation field descriptor for configuration chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="descriptor"/> is <c>null</c>.
    /// </exception>
    public static IFilterOperationFieldDescriptor StandardCost(
        this IFilterOperationFieldDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        var configuration = descriptor.Extend().Configuration;
        configuration.Flags &= ~CoreFieldFlags.FilterExpensiveOperationField;
        configuration.Flags |= CoreFieldFlags.FilterOperationField;
        RemoveCostDirectives(configuration);

        return descriptor;
    }

    /// <summary>
    /// Classifies the operation as high cost. Any previously configured cost,
    /// including explicit cost directives, is replaced and the last configuration call wins.
    /// </summary>
    /// <param name="descriptor">The filter operation field descriptor.</param>
    /// <returns>The filter operation field descriptor for configuration chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="descriptor"/> is <c>null</c>.
    /// </exception>
    public static IFilterOperationFieldDescriptor HighCost(
        this IFilterOperationFieldDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        var configuration = descriptor.Extend().Configuration;
        configuration.Flags &= ~CoreFieldFlags.FilterOperationField;
        configuration.Flags |= CoreFieldFlags.FilterExpensiveOperationField;
        RemoveCostDirectives(configuration);

        return descriptor;
    }

    internal static void RemoveCostDirectives(FilterOperationFieldConfiguration configuration)
    {
        var directives = configuration.Directives;

        for (var i = directives.Count - 1; i >= 0; i--)
        {
            if (IsCostDirective(directives[i].Value))
            {
                directives.RemoveAt(i);
            }
        }
    }

    internal static bool IsCostDirective(object value)
        => value is CostDirective or DirectiveNode { Name.Value: "cost" };

    internal static bool IsCostDirectiveType(Type type)
        => typeof(ICostDirective).IsAssignableFrom(type);

    internal static bool IsCostDirectiveName(string? name)
        => string.Equals(name, "cost", StringComparison.Ordinal);
}
