using System.Reflection;
using HotChocolate.Types.Descriptors;

namespace HotChocolate.Data.Filters;

internal sealed class IgnoreFilterFieldDescriptor
    : FilterFieldDescriptor
{
    private IgnoreFilterFieldDescriptor(
        IDescriptorContext context,
        string? scope,
        MemberInfo member)
        : base(context, scope)
    {
        Configuration.Member = member;
        Configuration.Ignore = true;
    }

    public static new FilterFieldDescriptor New(
        IDescriptorContext context,
        string? scope,
        MemberInfo member) =>
        new IgnoreFilterFieldDescriptor(context, scope, member);
}
