using HotChocolate.Types.Descriptors;

namespace HotChocolate.Types;

public interface IInputObjectTypeNameDependencyDescriptor
{
    IInputObjectTypeDescriptor DependsOn<TDependency>()
        where TDependency : IType;

    IInputObjectTypeDescriptor DependsOn(Type schemaType);

    IInputObjectTypeDescriptor DependsOn(TypeReference typeReference);
}
