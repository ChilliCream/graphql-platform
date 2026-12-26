using System.Reflection;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;

namespace Board;

/// <summary>
/// Changes the project that the field returns, with a middleware that is added when the field is created.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class MarkNameAttribute : ObjectFieldDescriptorAttribute
{
    protected override void OnConfigure(
        IDescriptorContext context,
        IObjectFieldDescriptor descriptor,
        MemberInfo? member)
        => descriptor.Extend().OnBeforeCreate(static configuration => configuration.MiddlewareConfigurations.Add(
            new(static next => async context =>
            {
                await next(context);
                if (context.Result is Project project)
                {
                    context.Result = project with { Name = project.Name + "!" };
                }
            })));
}
