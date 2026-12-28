namespace Foam.AspNetCore.Tests;

internal sealed record ProductNotFound(int Id) : ProductError, IProductError, IErrorWithId;
