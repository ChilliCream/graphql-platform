# Product catalog

This ASP.NET Core Minimal API uses Foam to read products and categories, then checks a product before it saves or deletes it. It starts with two products each time it runs. Product 1 is a writable Notebook in Stationery. Product 2 is a read-only Desk Lamp that still references discontinued category 2.

## Run the API

From `Foam/`, use the .NET 11 SDK.

```sh
dotnet restore examples/Catalog --locked-mode
dotnet run --project examples/Catalog --no-restore -- --urls http://127.0.0.1:5080
```

In another shell, try the individual lookups and the combined view. The status is shown beside each request.

```sh
base=http://127.0.0.1:5080
curl -i "$base/products"               # 200 Both products
curl -i "$base/products/1"             # 200 Notebook
curl -i "$base/categories/1"           # 200 Stationery
curl -i "$base/categories/2"           # 404 category_not_found
curl -i "$base/products/1/details"     # 200 Notebook with categoryName "Stationery"
curl -i "$base/products/999/details"   # 404 product_not_found
curl -i "$base/products/2/details"     # 409 category_not_found
```

## Chain two lookups

[GetProductById](Steps/GetProductById.cs) returns a product or `ProductNotFound`. [GetCategoryById](Steps/GetCategoryById.cs) returns a category or `CategoryNotFound`. Each lookup also serves its own GET route. The details route runs [GetProductDetails](Steps/GetProductDetails.cs), which uses the category ID from the first lookup to run the second.

```csharp
private IStep<ProductDetails> Execute()
    => from product in GetProductById(Id)
       from category in GetCategoryById(product.CategoryId)
       select new ProductDetails(product.Id, product.Name, category.Id, category.Name, product.IsWritable);
```

If the product lookup fails, Foam returns its error and skips the category lookup. Foam includes both possible failures in the generated `GetProductDetails.Error` type. The [HTTP endpoint](CatalogEndpoints.cs) runs the step with the injected `IStepExecutor` and matches the product, or either error, in one `switch`.

```csharp
using static Catalog.Steps;

return await executor.ExecuteAsync(GetProductDetails(id), cancellationToken) switch
{
    ProductDetails details => Results.Ok(details),
    ProductNotFound error => ProductMissing(error),
    CategoryNotFound error => CategoryMissing(error)
};
```

## Evolve the update

To try the update before the write rule, make these three edits in a scratch checkout of the repository.

1. In [UpdateProduct.cs](Steps/UpdateProduct.cs), remove the line `where CanWrite(product)` from `UpdateProduct.Execute`.
2. In [SaveProduct.cs](Steps/SaveProduct.cs), remove `[Requires<Writable>]` from the `Product` parameter of `SaveProduct`.
3. In [CatalogEndpoints.cs](CatalogEndpoints.cs), remove `AccessDenied error => ProductReadOnly(error),` from `UpdateProductAsync` only. Keep the matching case in `DeleteProductAsync`.

From `Foam/`, run `dotnet build examples/Catalog` to build this version.

Before the write rule, `SaveProduct` takes a product without a precondition. This update loads the product and the replacement category, then saves the changes. Its generated error cases are `ProductNotFound`, `CategoryNotFound` and `ProductChanged`. The last case covers a concurrent update or delete.

```csharp
private IStep<Product> Execute()
    => from product in GetProductById(Id)
       from category in GetCategoryById(CategoryId)
       from updated in SaveProduct(product, Name, category)
       select updated;
```

[CanWrite](Steps/CanWrite.cs) declares `[Ensures<Writable>]` on its product input. Foam trusts a `true` answer from `IsWritable` because of `[Proves<Writable>]` and verifies that `CanWrite` succeeds only on that answer for the same product snapshot. Restore `[Requires<Writable>]` on the `Product` parameter of `SaveProduct`. Building without the check now gives `FOAM401` at the `product` argument of `SaveProduct`.

Add the check between the lookup and the write. [GetProductById](Steps/GetProductById.cs) stays the lookup that the GET route uses, and the check sits next to the write it protects.

```diff
     => from product in GetProductById(Id)
+       where CanWrite(product)
        from category in GetCategoryById(CategoryId)
```

Foam adds `AccessDenied` to `UpdateProduct.Error`. Restore the `AccessDenied` case in `UpdateProductAsync` to map it to `403`. To see both compiler checks, temporarily remove `where CanWrite(product)` again and build. Foam reports `FOAM401` at the save. If you remove `[Requires<Writable>]` from `SaveProduct` too, C# reports `CS8121` at the endpoint's `AccessDenied` arm because the update can no longer produce that case. Restore both to continue.

[DeleteProduct](Steps/DeleteProduct.cs) runs the same check with `Do` before it removes the product. [CatalogStore](Model/CatalogStore.cs) applies each change only if the checked snapshot is still current.

Try the writes against a freshly started server. On a fresh run the POST creates product 3 and returns its URL in the `Location` header. Both write bodies take `name` and `categoryId`.

```sh
curl -i -X PUT -H 'Content-Type: application/json' \
  -d '{"name":"New Lamp","categoryId":1}' "$base/products/2"  # 403 access_denied
curl -i -X DELETE "$base/products/2"                        # 403 access_denied
curl -i "$base/products/2"                                  # 200 Desk Lamp, category 2

curl -i -H 'Content-Type: application/json' \
  -d '{"name":"Pencil","categoryId":1}' "$base/products"      # 201 Created, /products/3
curl -i -X PUT -H 'Content-Type: application/json' \
  -d '{"name":"Blue Pencil","categoryId":1}' "$base/products/3"  # 200 Blue Pencil
curl -i "$base/products/3"                                  # 200 Blue Pencil
curl -i -X DELETE "$base/products/3"                        # 204 No Content
curl -i "$base/products/3"                                  # 404 product_not_found
```

## Run the smoke test

From `Foam/`, build in Release and run the script. It starts a fresh server on a temporary loopback port, checks the HTTP responses, and stops the server.

```sh
dotnet build examples/Catalog -c Release
sh examples/Catalog/smoke-test.sh
```
