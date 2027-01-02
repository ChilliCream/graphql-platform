using System.Runtime.InteropServices;

namespace Mocha.Features;

internal sealed class FailureCheckFeature
{
    private readonly List<(Type Type, Func<object, bool> IsFailure)> _checks = [];

    public void Add<TResponse>(Func<TResponse, bool> isFailure)
        where TResponse : notnull
        => _checks.Add((
            Nullable.GetUnderlyingType(typeof(TResponse)) ?? typeof(TResponse),
            response => response is TResponse typed && isFailure(typed)));

    public bool CanApply(Type responseType)
    {
        responseType = Nullable.GetUnderlyingType(responseType) ?? responseType;

        foreach (var check in _checks)
        {
            if (CanMatch(check.Type, responseType))
            {
                return true;
            }
        }

        return false;
    }

    public bool IsFailure(object? response)
    {
        if (response is null)
        {
            return false;
        }

        foreach (var check in _checks)
        {
            if (check.IsFailure(response))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CanMatch(Type checkType, Type responseType)
    {
        if (checkType.IsAssignableFrom(responseType))
        {
            return true;
        }

        if (IsExactType(responseType))
        {
            return checkType.IsInterface && CanSupplyInterfacesDynamically(responseType);
        }

        if (IsExactType(checkType))
        {
            return responseType.IsAssignableFrom(checkType)
                || (responseType.IsInterface && CanSupplyInterfacesDynamically(checkType));
        }

        if (IsNonVariantClass(checkType) && IsNonVariantClass(responseType))
        {
            return responseType.IsAssignableFrom(checkType);
        }

        return true;
    }

    private static bool IsExactType(Type type)
        => type.IsValueType || (type.IsSealed && IsNonVariantClass(type));

    private static bool IsNonVariantClass(Type type)
        => type.IsClass && !type.IsArray && !typeof(Delegate).IsAssignableFrom(type);

    // A dynamic cast can succeed without static interface membership.
    private static bool CanSupplyInterfacesDynamically(Type type)
        => typeof(IDynamicInterfaceCastable).IsAssignableFrom(type);
}
