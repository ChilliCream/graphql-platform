using HotChocolate.Types.Descriptors;

namespace HotChocolate.Types;

public interface IEnumTypeNameDependencyDescriptor
{
    IEnumTypeDescriptor DependsOn<TDependency>()
        where TDependency : IType;

    IEnumTypeDescriptor DependsOn(Type schemaType);

    IEnumTypeDescriptor DependsOn(TypeReference typeReference);
}
