using HotChocolate.Types.Descriptors;

namespace HotChocolate.Types;

public interface IEnumTypeNameDependencyDescriptor<T>
{
    IEnumTypeDescriptor<T> DependsOn<TDependency>()
        where TDependency : IType;

    IEnumTypeDescriptor<T> DependsOn(Type schemaType);

    IEnumTypeDescriptor<T> DependsOn(TypeReference typeReference);
}
