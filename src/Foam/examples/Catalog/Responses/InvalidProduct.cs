namespace Catalog;

internal sealed record InvalidProduct
{
    public string Code => "invalid_product";

    public string Message => "Supply a name and a positive category ID.";
}
