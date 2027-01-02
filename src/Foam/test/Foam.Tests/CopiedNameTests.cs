using Foam.Testing;
using static Foam.Flow;
using static Foam.Tests.CopiedStepsExtensions;

namespace Foam.Tests;

// A generated copy of an expression reads each variable that the authored expression reads. Each of these
// compositions declares the same name a second time, where a match by name takes the wrong one.
public sealed class CopiedNameTests
{
    [Fact]
    public async Task Run_Should_ReadTheOuterVariable_When_AnArmOfTheConditionDeclaresItsName()
        => await AssertValue(CopiedNameArm.Plan, new("abcdef"), 6);

    [Fact]
    public async Task Run_Should_ReadTheOuterVariable_When_AQueryOfTheConditionDeclaresItsName()
        => await AssertValue(CopiedNameQuery.Plan, new(7, [1]), 6);

    [Fact]
    public async Task Run_Should_ReadTheOuterVariable_When_AForConditionBelowDeclaresItsName()
        => await AssertValue(CopiedNameForCondition.Plan, new("four"), 4);

    [Fact]
    public async Task Run_Should_ReadTheOuterVariable_When_AJoinKeyDeclaresItsName()
        => await AssertValue(CopiedNameJoinKey.Plan, new("four"), 5);

    [Fact]
    public async Task Run_Should_ReadTheOuterVariable_When_AnOrderKeyDeclaresItsName()
        => await AssertValue(CopiedNameOrderKey.Plan, new("four"), 2);

    [Fact]
    public async Task Run_Should_ReadTheOuterVariable_When_AnEmbeddedStatementDeclaresItsName()
        => await AssertValue(CopiedNameEmbedded.Plan, new("four"), 4);

    [Fact]
    public async Task Run_Should_ReadTheMember_When_AQueryOfTheConditionDeclaresItsName()
        => await AssertValue(CopiedNameMember.Plan, new([1]), 11);

    [Fact]
    public async Task Run_Should_ReadTheMemberAndTheVariable_When_TheyShareAName()
        => await AssertValue(CopiedNameShared.Plan, new("abcdef"), 17);

    [Fact]
    public async Task Run_Should_ReadTheConditionVariable_When_TheCompositionReadsItAfterTheConditional()
        => await AssertValue(CopiedNameAfter.Plan, new("abcdef"), 6);

    [Fact]
    public async Task Run_Should_ReadTheConditionVariable_When_TheMatchedExpressionDeclaresIt()
        => await AssertValue(CopiedNameMatched.Plan, new("abcdef"), 6);

    [Fact]
    public async Task Run_Should_ReadTheLocal_When_AValidateBranchReadsTheNameOfAMember()
        => await AssertValue(CopiedNameValidatePlain.Plan, new("abcdef"), 17);

    [Fact]
    public async Task Run_Should_ReadTheLocal_When_AValidateBranchReadsItInANestedLambda()
        => await AssertValue(CopiedNameValidateNested.Plan, new("abcdef"), 20);

    [Fact]
    public async Task Run_Should_ReadTheLocal_When_AValidateBranchReadsAPatternVariable()
        => await AssertValue(CopiedNameValidatePattern.Plan, new("abcdef"), 17);

    [Fact]
    public async Task Run_Should_ReadTheOuterVariable_When_AnArmOfAConditionInAValidateBranchDeclaresItsName()
        => await AssertValue(CopiedNameValidateArm.Plan, new("abcdef"), 6);

    [Fact]
    public async Task Run_Should_ReadTheTupleItem_When_ValidateIsMappedWithTheNameOfAMember()
        => await AssertValue(CopiedNameValidateItem.Plan, new("abcdef"), 17);

    [Fact]
    public async Task Run_Should_ReadTheLocal_When_AParallelForEachBodyReadsTheNameOfAMember()
        => await AssertValue(CopiedNameParallelPlain.Plan, new("abcdef", [1, 2]), 37);

    [Fact]
    public async Task Run_Should_ReadTheLocal_When_AParallelForEachBodyReadsItInANestedLambda()
        => await AssertValue(CopiedNameParallelNested.Plan, new("abcdef", [1, 2]), 37);

    [Fact]
    public async Task Run_Should_ReadTheLocal_When_AParallelForEachBodyReadsAPatternVariable()
        => await AssertValue(CopiedNameParallelPattern.Plan, new("abcdef", [1, 2]), 37);

    [Fact]
    public async Task Run_Should_ReadTheItem_When_TheItemHasTheNameOfAMember()
        => await AssertValue(CopiedNameParallelItem.Plan, new("abcdef", [1, 2]), 25);

    [Fact]
    public async Task Run_Should_ReadTheLocal_When_TheLimitOfAParallelForEachReadsTheNameOfAMember()
        => await AssertValue(CopiedNameParallelLimit.Plan, new("abcdef", [1, 2]), 37);

    [Fact]
    public async Task Run_Should_ReadTheOuterVariable_When_AnArmInAParallelForEachBodyDeclaresItsName()
        => await AssertValue(CopiedNameParallelArm.Plan, new("abcdef", [1, 2]), 15);

    [Fact]
    public async Task Run_Should_ReadTheTupleItem_When_AWideValidateIsMappedWithTheNameOfAMember()
        => await AssertValue(CopiedNameValidateWide.Plan, new("abcdef"), 24);

    [Fact]
    public async Task Run_Should_ReadTheOuterLocal_When_ABranchOfValidateDeclaresTheSameName()
        => await AssertValue(CopiedNameValidateShadow.Plan, new("abcdef"), 8);

    [Fact]
    public async Task Run_Should_ReadTheOuterLocal_When_TheItemOfAParallelForEachDeclaresTheSameName()
        => await AssertValue(CopiedNameParallelShadow.Plan, new("abcdef", [1, 2]), 31);

    [Fact]
    public async Task Run_Should_ReadTheConditionVariable_When_ALocalFunctionAfterAReturnReadsIt()
        => await AssertValue(CopiedNameFunctionAfterReturn.Plan, new("abcdef"), 6);

    [Fact]
    public async Task Run_Should_ReadTheConditionVariable_When_ALocalFunctionAfterAnEndlessLoopReadsIt()
        => await AssertValue(CopiedNameFunctionAfterLoop.Plan, new("abcdef"), 6);

    [Fact]
    public async Task Run_Should_ReadTheConditionVariable_When_ALabelReachedByGotoReadsIt()
        => await AssertValue(CopiedNameLabel.Plan, new("abcdef"), 6);

    [Fact]
    public async Task Run_Should_ReadTheConditionVariable_When_AStepMethodHasTheNameOfTheOperator()
        => await AssertValue(CopiedNameOperator.Plan, new(5), 50);

    [Fact]
    public async Task Run_Should_TypeTheValueByTheVariable_When_APatternVariableHasTheNameOfAMember()
        => await AssertValue(CopiedNameTypedPattern.Plan, new(7), 30);

    [Fact]
    public async Task Run_Should_TypeTheValueByTheVariable_When_TheCompositionReadsTheConditionVariableAfterTheConditional()
        => await AssertValue(CopiedNameTypedAfter.Plan, new(7), 40);

    [Fact]
    public async Task Run_Should_TypeTheValueByTheVariable_When_APatternVariableHasTheNameOfAnOuterValue()
        => await AssertValue(CopiedNameTypedOuter.Plan, new(7), 30);

    [Fact]
    public async Task Run_Should_TypeTheValueByTheVariable_When_AnArmVariableHasTheNameOfAnOuterValue()
        => await AssertValue(CopiedNameTypedArm.Plan, new(7), 30);

    [Fact]
    public async Task Run_Should_ReadThePatternVariable_When_AMemberOfItsTypeHasItsName()
        => await AssertValue(CopiedNameSameMember.Plan, new(7), 14);

    [Fact]
    public async Task Run_Should_ReadThePatternVariable_When_AnOuterValueOfItsTypeHasItsName()
        => await AssertValue(CopiedNameSameOuter.Plan, new(7), 14);

    [Fact]
    public async Task Run_Should_ReadThePatternVariable_When_ItMatchesAPartOfAComputedValue()
        => await AssertValue(CopiedNameComputedPart.Plan, new("four"), 9);

    [Fact]
    public async Task Run_Should_ReadTheResource_When_AMemberOfItsTypeHasItsName()
        => await AssertValue(CopiedNameResource.Plan, new("four"), 5);

    [Fact]
    public async Task Run_Should_TypeTheWrapperChildByTheVariable_When_AnArmVariableHasTheNameOfAnOuterValue()
        => await AssertValue(CopiedNameTypedChild.Plan, new(7), 30);

    [Fact]
    public async Task Run_Should_TypeADirectReadByTheVariable_When_TheCompositionReadsItAfterTheConditional()
        => await AssertValue(CopiedNameTypedInput.Plan, new(7, 1.5), 30);

    [Fact]
    public async Task Run_Should_TypeOkByTheVariable_When_TheCompositionReadsItAfterTheConditional()
        => await AssertValue(CopiedNameTypedOk.Plan, new(7, 1.5), 30);

    // C# deconstructs a copy of the struct, so the second Deconstruct counts from the same start.
    [Fact]
    public async Task Run_Should_DeconstructACopy_When_TwoProjectionsDeconstructTheVariable()
        => await AssertValue(CopiedNameDeconstruct.Plan, new(default), 11);

    [Fact]
    public async Task Run_Should_ReadTheStruct_When_ItsGettersAreNotReadonly()
        => await AssertValue(CopiedNameGetter.Plan, new(new(3, 4)), 28);

    [Fact]
    public async Task Run_Should_EnumerateTheStruct_When_ItsGetEnumeratorIsNotReadonly()
        => await AssertValue(CopiedNameEnumerate.Plan, new(new(3, 4)), 14);

    [Fact]
    public async Task Run_Should_KeepTheCheck_When_TheConditionReadsAGetterOfTheCheckedStruct()
        => await AssertValue(CopiedNameChecked.Plan, new(new(3, 4)), 12);

    // C# copies a tuple literal that is nested in another one, so both patterns count from the same start.
    [Fact]
    public async Task Run_Should_MatchACopy_When_ATupleInATupleHoldsTheVariable()
        => await AssertValue(CopiedNameNestedTuple.Plan, new(default), 11);

    [Fact]
    public async Task Run_Should_ReadTheInlineArray_When_ALoopTakesReadonlyRefs()
        => await AssertValue(CopiedNameReadonlyLoop.Plan, new(3), 9);

    // The array is shared by every copy of the struct, so the first call reaches the second one.
    [Fact]
    public async Task Run_Should_SeeTheChange_When_AReadonlyPropertyReturnsARefToAnArray()
        => await AssertValue(CopiedNameSharedRef.Plan, new(1), 3);

    private static async Task AssertValue<TStep>(Plan<TStep, int> plan, TStep step, int expected)
        where TStep : IStep<int>
    {
        var compiled = await StepRuntime.Default.ExecuteAsync(plan, step, default);
        var walked = await StepRuntime.Default.ExecuteAsync(plan.WithoutCompiledMethods(), step, default);

        Assert.Equal(expected, compiled.Value);
        Assert.Equal(expected, walked.Value);
    }
}

public static partial class CopiedSteps
{
    [Step]
    public sealed partial record CopiedNameValue(int Value)
    {
        private int Execute() => Value;
    }

    [Step]
    public sealed partial record CopiedNameLength(string Text)
    {
        private int Execute() => Text.Length;
    }
}

[Step]
public sealed partial record CopiedNameArm(string Text)
{
    private IStep<int> Execute()
        => Ok(Text)
            .Then(value =>
                Ok(0)
                    .Then<int, int>(zero =>
                        (
                            Text switch
                            {
                                { } value => value.Length > zero,
                                _ => false
                            })
                            ? CopiedNameLength(value)
                            : CopiedNameValue(0)
                    )
            );
}

[Step]
public sealed partial record CopiedNameQuery(int Number, int[] Items)
{
    private IStep<int> Execute()
        => Number is var half && (from item in Items where TryGive(out var half) select item).Any()
            ? CopiedNameValue((int)(half / 2 * 2))
            : CopiedNameValue(0);

    private static bool TryGive(out double value)
    {
        value = 1;
        return true;
    }
}

[Step]
public sealed partial record CopiedNameForCondition(string Text)
{
    private IStep<int> Execute()
        => Ok(Text)
            .Then(value =>
                Ok(0)
                    .Map(zero =>
                    {
                        int Read()
                        {
                            for (var length = value.Length; int.TryParse("1", out var value) && zero == 0;)
                            {
                                return length;
                            }
                            return -1;
                        }

                        return Read();
                    })
            );
}

[Step]
public sealed partial record CopiedNameJoinKey(string Text)
{
    private IStep<int> Execute()
        => Text is { } value
            ? Ok(0)
                .Map(zero =>
                    (
                        from left in new[] { 1 }
                        join right in new[] { zero }
                            on (int.TryParse("1", out var value) ? value : 0) equals right + value.Length - 3
                        select 5).FirstOrDefault()
                )
            : Ok(-1);
}

[Step]
public sealed partial record CopiedNameOrderKey(string Text)
{
    private IStep<int> Execute()
        => Text is { } value
            ? Ok(0)
                .Map(zero =>
                    (
                        from item in new[] { 2, 1 }
                        orderby int.TryParse("1", out var value) ? zero : 0, item * (value.Length - 5)
                        select item).First()
                )
            : Ok(-1);
}

[Step]
public sealed partial record CopiedNameEmbedded(string Text)
{
    private IStep<int> Execute()
        => Text is { } value
            ? Ok(0)
                .Map(zero =>
                {
                    int Read()
                    {
                        if (zero != 0)
                        { }
                        else if (int.TryParse("1", out var value))
                        { }
                        return value.Length;
                    }

                    return Read();
                })
            : Ok(-1);
}

[Step]
public sealed partial record CopiedNameMember(int[] Items)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => (from item in Items where int.TryParse("1", out var Value) select item).Any()
            ? CopiedNameLength(Value)
            : CopiedNameValue(0);
}

[Step]
public sealed partial record CopiedNameShared(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute() => Ok(Text).Then(Value => Ok(0).Map(zero => this.Value.Length + Value.Length + zero));
}

[Step]
public sealed partial record CopiedNameAfter(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => (!TryGet(Text, out var Value) ? CopiedNameValue(1) : CopiedNameValue(0)).Map(chosen =>
            chosen + Value.Length
        );

    private static bool TryGet(string text, out string value)
    {
        value = text;
        return true;
    }
}

[Step]
public sealed partial record CopiedNameMatched(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute() => TryGet(Text, out var Value) is true ? CopiedNameLength(Value) : CopiedNameValue(0);

    private static bool TryGet(string text, out string value)
    {
        value = text;
        return true;
    }
}

public sealed record CopiedNameRejected;

public static partial class CopiedSteps
{
    [Step]
    public readonly partial record struct CopiedNameRequire(int Value)
    {
        private Result<Unit> Execute() => Value > 0 ? Ok() : Error(new CopiedNameRejected());
    }

    [Step]
    public readonly partial record struct CopiedNameLater(int Value)
    {
        private async ValueTask<int> Execute()
        {
            await Task.Yield();
            return Value;
        }
    }
}

[Step]
public sealed partial record CopiedNameValidatePlain(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Ok(Text)
            .Then(Value =>
                Validate(CopiedNameRequire(1), Ok(0).Map(zero => this.Value.Length + Value.Length + zero))
                    .Map((_, sum) => sum)
            );
}

[Step]
public sealed partial record CopiedNameValidateNested(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Ok(Text)
            .Then(Value =>
                Validate(
                        CopiedNameRequire(1),
                        Ok(1).Then(one => Ok(2).Map(two => this.Value.Length + Value.Length + one + two)))
                    .Map((_, sum) => sum)
            );
}

[Step]
public sealed partial record CopiedNameValidatePattern(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Text is { } Value
            ? Validate(CopiedNameRequire(1), Ok(0).Map(zero => this.Value.Length + Value.Length + zero))
                .Map((_, sum) => sum)
            : Ok(-1);
}

[Step]
public sealed partial record CopiedNameValidateArm(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Ok(Text)
            .Then(Value =>
                Validate(
                        CopiedNameRequire(1),
                        Ok(0)
                            .Then<int, int>(zero =>
                                (
                                    Text switch
                                    {
                                        { } Value => Value.Length > zero,
                                        _ => false
                                    })
                                    ? CopiedNameLength(Value)
                                    : CopiedNameValue(0)
                            ))
                    .Map((_, length) => length)
            );
}

[Step]
public sealed partial record CopiedNameValidateItem(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Validate(CopiedNameRequire(1), Ok(Text)).Map((_, Value) => this.Value.Length + Value.Length);
}

[Step]
public sealed partial record CopiedNameParallelPlain(string Text, int[] Items)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Ok(Text)
            .Then(Value =>
                ParallelForEach(Items, item => CopiedNameLater(item + this.Value.Length + Value.Length))
                    .Map(values => values.Sum())
            );
}

[Step]
public sealed partial record CopiedNameParallelNested(string Text, int[] Items)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Ok(Text)
            .Then(Value =>
                ParallelForEach(
                        Items,
                        item => Ok(item).Then(next => CopiedNameLater(next + this.Value.Length + Value.Length)))
                    .Map(values => values.Sum())
            );
}

[Step]
public sealed partial record CopiedNameParallelPattern(string Text, int[] Items)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Text is { } Value
            ? ParallelForEach(Items, item => CopiedNameLater(item + this.Value.Length + Value.Length))
                .Map(values => values.Sum())
            : Ok(-1);
}

[Step]
public sealed partial record CopiedNameParallelItem(string Text, int[] Items)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => ParallelForEach(Items, Value => CopiedNameLater(Value + this.Value.Length)).Map(values => values.Sum());
}

[Step]
public sealed partial record CopiedNameParallelLimit(string Text, int[] Items)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Ok(Text)
            .Then(Value =>
                ParallelForEach(
                        Items,
                        item => CopiedNameLater(item + this.Value.Length + Value.Length),
                        Value.Length - 4)
                    .Map(values => values.Sum())
            );
}

[Step]
public sealed partial record CopiedNameParallelArm(string Text, int[] Items)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Ok(Text)
            .Then(Value =>
                ParallelForEach(
                        Items,
                        item =>
                            (
                                Text switch
                                {
                                    { } Value => Value.Length > item,
                                    _ => false
                                })
                                ? CopiedNameLater(Value.Length + item)
                                : CopiedNameLater(0))
                    .Map(values => values.Sum())
            );
}

[Step]
public sealed partial record CopiedNameValidateWide(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Validate(CopiedNameRequire(1), Ok(1), Ok(2), Ok(Text), Ok(4))
            .Map((_, first, second, Value, fourth) => this.Value.Length + Value.Length + first + second + fourth);
}

[Step]
public sealed partial record CopiedNameValidateShadow(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Ok(Text)
            .Then(Value =>
                Validate(CopiedNameRequire(1), Ok(1).Map(Value => Value + 1)).Map((_, sum) => sum + Value.Length)
            );
}

[Step]
public sealed partial record CopiedNameParallelShadow(string Text, int[] Items)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Ok(Text)
            .Then(Value =>
                ParallelForEach(Items, Value => CopiedNameLater(Value + this.Value.Length))
                    .Map(values => values.Sum() + Value.Length)
            );
}

// These run with nullable warnings off: the member is read in a copy that misses the variable, where
// nullable warnings on report the unassigned variable instead.
#nullable disable
[Step]
public sealed partial record CopiedNameFunctionAfterReturn(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Text is { } Value
            ? Ok(0)
                .Map(zero =>
                {
                    return Read();

                    int Read() => Value.Length + zero;
                })
            : Ok(-1);
}

[Step]
public sealed partial record CopiedNameFunctionAfterLoop(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Text is { } Value
            ? Ok(0)
                .Map(zero =>
                {
                    while (true)
                    {
                        return Read();
                    }

                    int Read() => Value.Length + zero;
                })
            : Ok(-1);
}

[Step]
public sealed partial record CopiedNameLabel(string Text)
{
    private string Value => "member-long";

    private IStep<int> Execute()
        => Text is { } Value
            ? Ok(0)
                .Map(zero =>
                {
                    goto Done;
Done:
                    return Value.Length + zero;
                })
            : Ok(-1);
}

[Step]
public sealed partial record CopiedNameOperator(int Number)
{
    private int Name => 99;

    private int nameof(int value) => value * 10;

    private IStep<int> Execute()
        => CopiedNameValue(Number)
            .Then(item => item is var Name ? CopiedNameValue(0).Map(zero => nameof(Name)) : Ok(-1));
}

#nullable enable

// The type of a computed value is the type of the variable that the authored code reads. A match by name
// would take a member, or the value of an outer lambda, that has the same name.
[Step]
public sealed partial record CopiedNameTypedPattern(int Number)
{
    private double Q => 1.5;

    private IStep<int> Execute()
        => Number is var Q ? CopiedNameValue(0).Map(x => Q + x).Map(y => (int)(y / 2 * 10)) : Ok(0);
}

[Step]
public sealed partial record CopiedNameTypedAfter(int Number)
{
    private double Q => 1.5;

    private IStep<int> Execute()
        => (Number is var Q ? CopiedNameValue(1) : CopiedNameValue(0)).Map(x => Q + x + 1).Map(y => (int)(y / 2 * 10));
}

[Step]
public sealed partial record CopiedNameTypedOuter(int Number)
{
    private IStep<int> Execute()
        => Ok(1.5)
            .Then(Q =>
                Ok(0)
                    .Then(zero =>
                        Number is var Q ? CopiedNameValue(0).Map(x => Q + x).Map(y => (int)(y / 2 * 10)) : Ok(0)
                    )
            );
}

[Step]
public sealed partial record CopiedNameTypedArm(int Number)
{
    private IStep<int> Execute()
        => Ok(1.5)
            .Then(Q =>
                Ok(0)
                    .Then(zero =>
                        Number switch
                        {
                            var Q => CopiedNameValue(0).Map(x => Q + x).Map(y => (int)(y / 2 * 10))
                        }
                    )
            );
}

[Step]
public sealed partial record CopiedNameTypedChild(int Number)
{
    private IStep<int> Execute()
        => Ok(1.5)
            .Then(Q =>
                CopiedNameValue(Number)
                    .Then(value =>
                        value switch
                        {
                            var Q => CopiedNamePass(Ok(Q)).Map(y => (int)(y / 2 * 10))
                        }
                    )
            );
}

public static partial class CopiedSteps
{
    [Step]
    public sealed partial record CopiedNamePass<TValue>(IStep<TValue> Child)
    {
        private IStep<TValue> Execute() => Child;
    }
}

[Step]
public sealed partial record CopiedNameTypedInput(int Number, double Rate)
{
    private IStep<int> Execute()
        => (Number is var Rate ? CopiedNameValue(1) : CopiedNameValue(0)).Map(x => Rate).Map(y => (int)(y / 2 * 10));
}

[Step]
public sealed partial record CopiedNameTypedOk(int Number, double Rate)
{
    private IStep<int> Execute()
        => (Number is var Rate ? CopiedNameValue(1) : CopiedNameValue(0))
            .Then(x => Ok(Rate))
            .Map(y => (int)(y / 2 * 10));
}

// The value comes from a generated factory, so only the plan knows the type of the variable. The member or
// outer value of the same name and type must not take its place, and the composition must still build.
[Step]
public sealed partial record CopiedNameSameMember(int Number)
{
    private int Total => 99;

    private IStep<int> Execute()
        => CopiedNameValue(Number)
            .Then(value => value is var Total ? CopiedNameValue(0).Map(x => Total + x).Map(y => y + Total) : Ok(-1));
}

[Step]
public sealed partial record CopiedNameSameOuter(int Number)
{
    private IStep<int> Execute()
        => CopiedNameValue(3)
            .Then(Q =>
                CopiedNameValue(Number)
                    .Then(value => value is var Q ? CopiedNameValue(0).Map(x => Q + x).Map(y => y + Q) : Ok(-1))
            );
}

[Step]
public sealed partial record CopiedNameComputedPart(string Text)
{
    private int Total => 99;

    private IStep<int> Execute()
        => CopiedNameValue(0)
            .Map(zero => Text + zero)
            .Then(text =>
                text is { Length: var Total } ? CopiedNameValue(-1).Map(x => Total + x).Map(y => y + Total) : Ok(-1)
            );
}

public sealed class CopiedNameHolder(string text) : IDisposable
{
    public string Text => text;

    public void Dispose() { }
}

public static partial class CopiedSteps
{
    [Step]
    public sealed partial record CopiedNameOpen(string Text)
    {
        private CopiedNameHolder Execute() => new(Text);
    }
}

[Step]
public sealed partial record CopiedNameResource(string Text)
{
    private CopiedNameHolder Holder => new("member");

    private IStep<int> Execute()
        => Flow.Using(CopiedNameOpen(Text), Holder => CopiedNameValue(1).Map(x => Holder.Text.Length + x).Map(y => y));
}

public record struct CopiedNameLine(int Price, int Count)
{
    public int Total => Price * Count;

    public int this[int index] => index == 0 ? Price : Count;

    public IEnumerator<int> GetEnumerator()
    {
        yield return Price;
        yield return Count;
    }
}

public struct CopiedNameCounter
{
    private int _count;

    public void Deconstruct(out int count, out int next)
    {
        count = ++_count;
        next = count + 1;
    }
}

[Step]
public sealed partial record CopiedNameDeconstruct(CopiedNameCounter Counter)
{
    private IStep<int> Execute()
        => (Counter is var counter ? CopiedNameValue(0) : CopiedNameValue(1))
            .Map(x =>
            {
                var (count, _) = counter;
                return x + count;
            })
            .Map(x =>
            {
                var (count, _) = counter;
                return x * 10 + count;
            });
}

[Step]
public sealed partial record CopiedNameGetter(CopiedNameLine Line)
{
    private IStep<int> Execute()
        => Ok(Line)
            .Then(line =>
                (line is { Total: 12 } ? CopiedNameValue(line.Total) : CopiedNameValue(0)).Map(x =>
                    x + line.Total + line[1]
                )
            );
}

[Step]
public sealed partial record CopiedNameEnumerate(CopiedNameLine Line)
{
    private IStep<int> Execute()
        => Ok(Line)
            .Then(line =>
                CopiedNameValue(0)
                    .Map(sum =>
                    {
                        foreach (var item in line)
                        {
                            sum += item;
                        }
                        return sum;
                    })
                    .Map(sum => sum + line.Price + line.Count)
            );
}

public static partial class CopiedSteps
{
    [Step]
    public sealed partial record CopiedNameCheckLine([Ensures<CopiedNameWritable>] CopiedNameLine Line)
    {
        private static bool IsCopiedNameWritable([Proves<CopiedNameWritable>] CopiedNameLine line) => line.Total > 0;

        private IStep<Unit> Execute() => IsCopiedNameWritable(Line) ? Ok() : Error(new CopiedNameRejected());
    }
}

public sealed class CopiedNameWritable;

public static partial class CopiedSteps
{
    [Step]
    public readonly partial record struct CopiedNameSaveLine([Requires<CopiedNameWritable>] CopiedNameLine Line)
    {
        private int Execute() => Line.Price * Line.Count;
    }
}

[Step]
public sealed partial record CopiedNameChecked(CopiedNameLine Line)
{
    private IStep<int> Execute()
        => CopiedNameCheckLine(Line)
            .Then(_ =>
                Line is var line && line.Total == 12
                    ? CopiedNameSaveLine(line).Map(price => price)
                    : CopiedNameValue(0).Map(zero => zero)
            );
}

[Step]
public sealed partial record CopiedNameNestedTuple(CopiedNameCounter Counter)
{
    private IStep<int> Execute()
        => Ok(Counter)
            .Then(counter =>
                CopiedNameValue(0)
                    .Map(x => (1, (counter, 2)) is (_, ((var count, _), _)) ? x + count : x)
                    .Map(x => (1, (counter, 2)) is (_, ((var count, _), _)) ? x * 10 + count : x)
            );
}

[System.Runtime.CompilerServices.InlineArray(2)]
public struct CopiedNamePair
{
    private int _first;

    public static CopiedNamePair Create(int value)
    {
        var pair = default(CopiedNamePair);
        pair[0] = value;
        pair[1] = value;
        return pair;
    }
}

[Step]
public sealed partial record CopiedNameReadonlyLoop(int Value)
{
    private IStep<int> Execute()
        => Ok(CopiedNamePair.Create(Value))
            .Then(pair =>
                CopiedNameValue(0)
                    .Map(sum =>
                    {
                        foreach (ref readonly var item in pair)
                        {
                            sum += item;
                        }
                        return sum;
                    })
                    .Map(sum => sum + pair[0])
            );
}

public struct CopiedNameTally
{
    private int _count;

    public int Next() => ++_count;
}

public readonly struct CopiedNameCell(CopiedNameTally[] items)
{
    public ref CopiedNameTally First => ref items[0];
}

[Step]
public sealed partial record CopiedNameSharedRef(int Size)
{
    private IStep<int> Execute()
        => Ok(new CopiedNameCell(new CopiedNameTally[Size]))
            .Then(cell => CopiedNameValue(0).Map(x => x + cell.First.Next()).Map(x => x + cell.First.Next()));
}
