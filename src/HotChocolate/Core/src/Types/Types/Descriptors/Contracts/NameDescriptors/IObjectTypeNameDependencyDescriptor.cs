using HotChocolate.Types.Descriptors;

namespace HotChocolate.Types;

public interface IObjectTypeNameDependencyDescriptor
{
    IObjectTypeDescriptor DependsOn<TDependency>()
        where TDependency : IType;

    IObjectTypeDescriptor DependsOn(Type schemaType);

    IObjectTypeDescriptor DependsOn(TypeReference typeReference);
}
