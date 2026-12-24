namespace Foam.HostingFixtures.Domain;

public interface IPriceList;

public interface IWarehouse;

[Step]
public sealed partial record GetPrice
{
    private int Execute(IPriceList prices) => 1;
}

[Step]
internal sealed partial record ReserveStock
{
    private int Execute(IWarehouse warehouse) => 1;
}
