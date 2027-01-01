using Microsoft.EntityFrameworkCore;
using Mocha.EntityFrameworkCore.Postgres.Properties;

namespace Mocha.Sagas.EfCore;

internal static class ThrowHelper
{
    public static DbUpdateConcurrencyException SagaStateModified()
        => new(SagaResources.PostgresSagaStore_StateModified);
}
