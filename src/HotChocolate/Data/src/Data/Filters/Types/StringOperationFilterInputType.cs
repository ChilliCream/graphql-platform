using HotChocolate.Types;

namespace HotChocolate.Data.Filters;

public class StringOperationFilterInputType : FilterInputType
{
    protected override void Configure(IFilterInputTypeDescriptor descriptor)
    {
        descriptor.Operation(DefaultFilterOperations.Equals).Type<StringType>().StandardCost();
        descriptor.Operation(DefaultFilterOperations.NotEquals).Type<StringType>().StandardCost();
        descriptor.Operation(DefaultFilterOperations.Contains).Type<StringType>().HighCost();
        descriptor.Operation(DefaultFilterOperations.NotContains).Type<StringType>().HighCost();
        descriptor.Operation(DefaultFilterOperations.In).Type<ListType<StringType>>().StandardCost();
        descriptor.Operation(DefaultFilterOperations.NotIn).Type<ListType<StringType>>().StandardCost();
        descriptor.Operation(DefaultFilterOperations.StartsWith).Type<StringType>().HighCost();
        descriptor.Operation(DefaultFilterOperations.NotStartsWith).Type<StringType>().HighCost();
        descriptor.Operation(DefaultFilterOperations.EndsWith).Type<StringType>().HighCost();
        descriptor.Operation(DefaultFilterOperations.NotEndsWith).Type<StringType>().HighCost();
    }
}
