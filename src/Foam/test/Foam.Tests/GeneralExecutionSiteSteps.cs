using static Foam.Flow;

namespace Foam.Tests;

internal static partial class Sites
{
    [Step]
    internal readonly partial record struct SiteRead(int Value)
    {
        private Result<int> Execute() => Ok(Value);
    }

    [Step]
    internal readonly partial record struct SiteCheck(int Value)
    {
        private Result<Unit> Execute() => Ok();
    }

    [Step]
    internal readonly partial record struct SiteReadResource(int Value)
    {
        private Result<int> Execute([Scoped] int resource) => Ok(Value + resource);
    }
}

[Step]
internal sealed partial record IdenticalSiteChoice(bool ChooseFirst)
{
    private IStep<int> Execute() => ChooseFirst ? Sites.SiteRead(42) : Sites.SiteRead(42);
}

internal static partial class Sites
{
    [Step]
    internal sealed partial record AmbiguousSiteScope<T>(IStep<T> Next, bool ChooseFirst)
    {
        private IStep<T> Execute() => ChooseFirst ? Provide(Next, 1) : Provide(Next, 2);
    }
}

[Step]
internal sealed partial record SuppliedSiteChoice(bool ChooseFirst)
{
    private IStep<int> Execute() => Sites.AmbiguousSiteScope<int>(Sites.SiteReadResource(40), ChooseFirst);
}

[Step]
internal sealed partial record RepeatedSiteChoice
{
    private IStep<int> Execute()
        => from first in new SuppliedSiteChoice(true)
           from second in new SuppliedSiteChoice(false)
           select first + second;
}

[Step]
internal sealed partial record ParenthesizedProjectionChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => ChooseFirst
            ? (from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select (value))
            : (from value in Sites.SiteRead(22) where Sites.SiteCheck(value) select value + 1);
}

[Step]
internal sealed partial record ReversedParenthesizedProjectionChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => ChooseFirst
            ? (from value in Sites.SiteRead(22) where Sites.SiteCheck(value) select value + 1)
            : (from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select (value));
}

[Step]
internal sealed partial record ParenthesizedIdentityChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => ChooseFirst
            ? (from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select (value))
            : (from value in Sites.SiteRead(22) where Sites.SiteCheck(value) select value);
}

[Step]
internal sealed partial record ReversedParenthesizedIdentityChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => ChooseFirst
            ? (from value in Sites.SiteRead(22) where Sites.SiteCheck(value) select value)
            : (from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select (value));
}

internal static partial class Sites
{
    [Step]
    internal readonly partial record struct AlternateSiteRead(int Value)
    {
        private Result<int> Execute() => Ok(Value);
    }
}

[Step]
internal sealed partial record CapturedAndParenthesizedChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => from outer in Sites.SiteRead(7)
           from inner in (
               ChooseFirst
                   ? (from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select outer)
                   : (from value in Sites.SiteRead(22) where Sites.SiteCheck(value) select (value)))
           select inner;
}

[Step]
internal sealed partial record ReversedCapturedAndParenthesizedChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => from outer in Sites.SiteRead(7)
           from inner in (
               ChooseFirst
                   ? (from value in Sites.SiteRead(22) where Sites.SiteCheck(value) select (value))
                   : (from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select outer))
           select inner;
}

[Step]
internal sealed partial record CapturedAndDistinctChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => from outer in Sites.SiteRead(7)
           from inner in (
               ChooseFirst
                   ? (from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select outer)
                   : (from value in Sites.AlternateSiteRead(22) where Sites.SiteCheck(value) select (value)))
           select inner;
}

[Step]
internal sealed partial record ReversedCapturedAndDistinctChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => from outer in Sites.SiteRead(7)
           from inner in (
               ChooseFirst
                   ? (from value in Sites.AlternateSiteRead(22) where Sites.SiteCheck(value) select (value))
                   : (from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select outer))
           select inner;
}

[Step]
internal sealed partial record CapturedAndIdentityChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => from outer in Sites.SiteRead(7)
           from inner in (
               ChooseFirst
                   ? (from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select outer)
                   : (from value in Sites.SiteRead(22) where Sites.SiteCheck(value) select value))
           select inner;
}

[Step]
internal sealed partial record ReversedCapturedAndIdentityChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => from outer in Sites.SiteRead(7)
           from inner in (
               ChooseFirst
                   ? (from value in Sites.SiteRead(22) where Sites.SiteCheck(value) select value)
                   : (from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select outer))
           select inner;
}

[Step]
internal sealed partial record QuerySelectForms(int Arm)
{
    private IStep<int> Execute()
        => Arm switch
        {
            0 => from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select value,
            1 => from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select @value,
            2 => from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select value!,
            3 => from value in Sites.SiteRead(11) select value,
            4 => from value in Sites.SiteRead(11) where Sites.SiteCheck(value) select (value),
            _ => from value in Sites.SiteRead(11) from other in Sites.SiteRead(value) select other
        };
}
