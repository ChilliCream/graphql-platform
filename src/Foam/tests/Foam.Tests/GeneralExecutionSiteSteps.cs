using static Foam.Flow;

namespace Foam.Tests;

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

[Step]
internal sealed partial record IdenticalSiteChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => ChooseFirst ? Steps.SiteRead(42) : Steps.SiteRead(42);
}

[Step]
internal sealed partial record AmbiguousSiteScope<T>(IStep<T> Next, bool ChooseFirst)
{
    private IStep<T> Execute()
        => ChooseFirst ? Provide(Next, 1) : Provide(Next, 2);
}

[Step]
internal sealed partial record SuppliedSiteChoice(bool ChooseFirst)
{
    private IStep<int> Execute() => Steps.AmbiguousSiteScope<int>(Steps.SiteReadResource(40), ChooseFirst);
}

[Step]
internal sealed partial record RepeatedSiteChoice
{
    private IStep<int> Execute()
        => from first in Steps.SuppliedSiteChoice(true)
           from second in Steps.SuppliedSiteChoice(false)
           select first + second;
}

[Step]
internal sealed partial record ParenthesizedProjectionChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => ChooseFirst
            ? (from value in Steps.SiteRead(11)
               where Steps.SiteCheck(value)
               select (value))
            : (from value in Steps.SiteRead(22)
               where Steps.SiteCheck(value)
               select value + 1);
}

[Step]
internal sealed partial record ReversedParenthesizedProjectionChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => ChooseFirst
            ? (from value in Steps.SiteRead(22)
               where Steps.SiteCheck(value)
               select value + 1)
            : (from value in Steps.SiteRead(11)
               where Steps.SiteCheck(value)
               select (value));
}

[Step]
internal sealed partial record ParenthesizedIdentityChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => ChooseFirst
            ? (from value in Steps.SiteRead(11)
               where Steps.SiteCheck(value)
               select (value))
            : (from value in Steps.SiteRead(22)
               where Steps.SiteCheck(value)
               select value);
}

[Step]
internal sealed partial record ReversedParenthesizedIdentityChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => ChooseFirst
            ? (from value in Steps.SiteRead(22)
               where Steps.SiteCheck(value)
               select value)
            : (from value in Steps.SiteRead(11)
               where Steps.SiteCheck(value)
               select (value));
}

[Step]
internal readonly partial record struct AlternateSiteRead(int Value)
{
    private Result<int> Execute() => Ok(Value);
}

[Step]
internal sealed partial record CapturedAndParenthesizedChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => from outer in Steps.SiteRead(7)
           from inner in (ChooseFirst
               ? (from value in Steps.SiteRead(11) where Steps.SiteCheck(value) select outer)
               : (from value in Steps.SiteRead(22) where Steps.SiteCheck(value) select (value)))
           select inner;
}

[Step]
internal sealed partial record ReversedCapturedAndParenthesizedChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => from outer in Steps.SiteRead(7)
           from inner in (ChooseFirst
               ? (from value in Steps.SiteRead(22) where Steps.SiteCheck(value) select (value))
               : (from value in Steps.SiteRead(11) where Steps.SiteCheck(value) select outer))
           select inner;
}

[Step]
internal sealed partial record CapturedAndDistinctChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => from outer in Steps.SiteRead(7)
           from inner in (ChooseFirst
               ? (from value in Steps.SiteRead(11) where Steps.SiteCheck(value) select outer)
               : (from value in Steps.AlternateSiteRead(22) where Steps.SiteCheck(value) select (value)))
           select inner;
}

[Step]
internal sealed partial record ReversedCapturedAndDistinctChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => from outer in Steps.SiteRead(7)
           from inner in (ChooseFirst
               ? (from value in Steps.AlternateSiteRead(22) where Steps.SiteCheck(value) select (value))
               : (from value in Steps.SiteRead(11) where Steps.SiteCheck(value) select outer))
           select inner;
}

[Step]
internal sealed partial record CapturedAndIdentityChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => from outer in Steps.SiteRead(7)
           from inner in (ChooseFirst
               ? (from value in Steps.SiteRead(11) where Steps.SiteCheck(value) select outer)
               : (from value in Steps.SiteRead(22) where Steps.SiteCheck(value) select value))
           select inner;
}

[Step]
internal sealed partial record ReversedCapturedAndIdentityChoice(bool ChooseFirst)
{
    private IStep<int> Execute()
        => from outer in Steps.SiteRead(7)
           from inner in (ChooseFirst
               ? (from value in Steps.SiteRead(22) where Steps.SiteCheck(value) select value)
               : (from value in Steps.SiteRead(11) where Steps.SiteCheck(value) select outer))
           select inner;
}

[Step]
internal sealed partial record QuerySelectForms(int Arm)
{
    private IStep<int> Execute()
        => Arm switch
        {
            0 => from value in Steps.SiteRead(11)
                 where Steps.SiteCheck(value)
                 select value,
            1 => from value in Steps.SiteRead(11)
                 where Steps.SiteCheck(value)
                 select @value,
            2 => from value in Steps.SiteRead(11)
                 where Steps.SiteCheck(value)
                 select value!,
            3 => from value in Steps.SiteRead(11)
                 select value,
            4 => from value in Steps.SiteRead(11)
                 where Steps.SiteCheck(value)
                 select (value),
            _ => from value in Steps.SiteRead(11)
                 from other in Steps.SiteRead(value)
                 select other
        };
}
