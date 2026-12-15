using HotChocolate.Types.Descriptors;

namespace HotChocolate.Types;

public interface IInterfaceTypeNameDependencyDescriptor
{
    IInterfaceTypeDescriptor DependsOn<TDependency>()
        where TDependency : IType;

    IInterfaceTypeDescriptor DependsOn(Type schemaType);

    IInterfaceTypeDescriptor DependsOn(TypeReference typeReference);
}
