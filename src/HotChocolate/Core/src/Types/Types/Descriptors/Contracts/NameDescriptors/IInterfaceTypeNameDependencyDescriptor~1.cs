using HotChocolate.Types.Descriptors;

namespace HotChocolate.Types;

public interface IInterfaceTypeNameDependencyDescriptor<T>
{
    IInterfaceTypeDescriptor<T> DependsOn<TDependency>()
        where TDependency : IType;

    IInterfaceTypeDescriptor<T> DependsOn(Type schemaType);

    IInterfaceTypeDescriptor<T> DependsOn(TypeReference typeReference);
}
