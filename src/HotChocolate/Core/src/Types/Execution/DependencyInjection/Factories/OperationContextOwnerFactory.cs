using HotChocolate.Execution.DependencyInjection;
using HotChocolate.Execution.Processing;
using Microsoft.Extensions.ObjectPool;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// <para>
/// The <see cref="OperationContextOwnerFactory"/> creates new instances of
/// <see cref="OperationContextOwner"/>.
/// </para>
/// <para>
/// Each create will create a new instance that MUST NOT be managed or tracked by the DI container.
/// </para>
/// <para>
/// The <see cref="OperationContextOwnerFactory"/> MUST be a singleton.
/// </para>
/// </summary>
internal sealed class OperationContextOwnerFactory : IFactory<OperationContextOwner>
{
    private readonly ObjectPool<OperationContext> _pool;

    public OperationContextOwnerFactory(ObjectPool<OperationContext> pool)
    {
        _pool = pool;
    }

    public OperationContextOwner Create() => new(_pool);
}
