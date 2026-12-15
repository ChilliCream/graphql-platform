using HotChocolate.Types.Descriptors;

namespace HotChocolate.Types;

public interface IUnionTypeNameDependencyDescriptor
{
    IUnionTypeDescriptor DependsOn<TDependency>()
        where TDependency : IType;

    IUnionTypeDescriptor DependsOn(Type schemaType);

    IUnionTypeDescriptor DependsOn(TypeReference typeReference);
}
