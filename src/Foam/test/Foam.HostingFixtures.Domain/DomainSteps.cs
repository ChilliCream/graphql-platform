using static Foam.Flow;

namespace Foam.HostingFixtures.Domain;

public sealed record SupplierNotFound(string Message);

public interface IPriceList;

public interface IWarehouse;

public interface IStock<T>;

[Step]
public sealed partial record GetPrice
{
    private int Execute(IPriceList prices) => 1;
}

[Step]
public sealed partial record FindSupplierNumber(int Id)
{
    private Result<int> Execute() => Error(new SupplierNotFound($"Supplier {Id} is not known."));
}

[Step]
public sealed partial record CountStock<T>
{
    private int Execute(IStock<T> stock) => 1;
}

[Step]
internal sealed partial record ReserveStock
{
    private int Execute(IWarehouse warehouse) => 1;
}
