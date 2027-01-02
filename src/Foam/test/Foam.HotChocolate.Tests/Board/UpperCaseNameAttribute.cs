using System.Reflection;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;

namespace Board;

/// <summary>
/// Changes the project that the field returns. It has no effect when the middleware gets the step instead.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class UpperCaseNameAttribute : ObjectFieldDescriptorAttribute
{
    protected override void OnConfigure(
        IDescriptorContext context,
        IObjectFieldDescriptor descriptor,
        MemberInfo? member)
        => descriptor.Use(next => async context =>
        {
            await next(context);
            if (context.Result is Project project)
            {
                context.Result = project with { Name = project.Name.ToUpperInvariant() };
            }
        });
}
