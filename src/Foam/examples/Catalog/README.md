# Product catalog

This ASP.NET Core Minimal API uses Foam to read products and categories, then checks a product before it saves or deletes it. It starts with two products each time it runs. Product 1 is a writable Notebook in Stationery. Product 2 is a read-only Desk Lamp that still references discontinued category 2.

## Run the API

From `Foam/`, use the .NET 11 SDK.

```sh
dotnet restore examples/Catalog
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

[Products.GetById](Products.cs) returns a product or `ProductNotFound`. [Categories.GetById](Categories.cs) returns a category or `CategoryNotFound`. Each lookup also serves its own GET route. The details route runs [GetProductDetails](Steps/GetProductDetails.cs), which uses the category ID from the first lookup to run the second.

```csharp
private IStep<ProductDetails> Execute()
    => from product in Products.GetById(Id)
       from category in Categories.GetById(product.CategoryId)
       select new ProductDetails(product.Id, product.Name, category.Id, category.Name, product.IsWritable);
```

If the product lookup fails, Foam returns its error and skips the category lookup. Both errors are in the generated `GetProductDetails.Error` type. The [HTTP handler](CatalogEndpoints.cs) returns the step. Foam runs it and sends the details as JSON with status 200.

```csharp
app.MapError((ProductNotFound error) => TypedResults.NotFound(new ProductMissing(error.ProductId)));
app.MapError((CategoryNotFound error) => TypedResults.Conflict(new CategoryMissing(error.CategoryId)));

app.MapGet("/products/{id:int}/details", (int id) => new GetProductDetails(id));
```

The app mappings apply to every step endpoint unless the route overrides them. The category lookup overrides `CategoryNotFound` to return 404 instead of 409.

## Evolve the update

To try the update without the write rule, make these edits in a scratch checkout:

1. Remove `where Products.CanWrite(product)` from [UpdateProduct.cs](Steps/UpdateProduct.cs).
2. Remove `[Requires<Writable>]` from the `Product` parameter in [Products.Write.cs](Products.Write.cs).

Keep the app's `MapError` for `AccessDenied`. Build and start the app as above. The update no longer declares that error and can update product 2. The delete still needs the mapping.

Restore `[Requires<Writable>]` on the `Product` parameter of `Products.Write.Save` and build. Foam reports `FOAM401` at the `product` argument of `Products.Write.Save` because nothing has checked it. Add `where Products.CanWrite(product)` after the lookup and build again: the build passes.

```diff
     => from product in Products.GetById(Id)
+       where Products.CanWrite(product)
        from category in Categories.GetById(CategoryId)
```

[Products.CanWrite](Products.cs) declares `[Ensures<Writable>]` on its product input. Foam trusts the `true` answer from `IsWritable` because of `[Proves<Writable>]` and verifies that `CanWrite` succeeds only on that answer for the same product snapshot.

The check adds `AccessDenied` to `UpdateProduct.Error`. Leave the check in place, remove the app's `MapError` for `AccessDenied` in [CatalogEndpoints.cs](CatalogEndpoints.cs), and start the app again. Startup fails with [FOAM931](https://chillicream.com/docs/foam/diagnostics/foam931), naming both the PUT and DELETE routes. Restore the mapping to return 403 for that error.

[DeleteProduct](Steps/DeleteProduct.cs) runs the same check with `Do` before it removes the product. [CatalogStore](Model/CatalogStore.cs) applies each change only if the checked snapshot is still current.

The POST uses `IStepExecutor` directly because it returns 201 Created with a `Location` header. The POST and PUT share an input filter that checks for a name and a positive category ID.

Try the writes against a freshly started server. The POST creates product 3. Both write bodies take `name` and `categoryId`.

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
