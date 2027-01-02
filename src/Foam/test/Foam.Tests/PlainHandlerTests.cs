using Foam.Testing;
using static Foam.Flow;
using static Foam.Tests.HandlerStepsExtensions;

namespace Foam.Tests;

public sealed class PlainHandlerTests
{
    private readonly StepExecutor _executor = new();

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task OrElse_Should_AdmitTheReturnedPlan_When_TheLegacyEntryThrows(
        bool cancelBeforeHandler,
        bool cancelInHandler)
    {
        using var cancellation = new CancellationTokenSource();
        var visits = 0;
        var handlerCalls = 0;
        var child = new PlanOnlyChild(() => ++visits);
        IStep<int> source = cancelBeforeHandler
            ? new CancelBeforeFailure(cancellation)
            : (Result<int>)Error(new PlainHandlerMissing(1));
        var step = source.OrElse(_ =>
        {
            handlerCalls++;
            if (cancelInHandler)
            {
                cancellation.Cancel();
            }

            return child;
        });

        if (cancelBeforeHandler)
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await _executor.ExecuteAsync(step, cancellation.Token)
            );
            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.Equal(0, visits);
        }
        else
        {
            // The handler is the call factory: cancellation during it does not revoke leaf admission.
            var result = await _executor.ExecuteAsync(step, cancellation.Token);
            Assert.Equal(1, result.Value);
            Assert.Equal(1, visits);
        }

        Assert.Equal(cancelBeforeHandler ? 0 : 1, handlerCalls);
    }

    [Fact]
    public async Task OrElse_Should_RunTheExplicitFallback_EvenWhenItIsTheErrorObject()
    {
        IStep<int> fallback = new PlanOnlyChild(() => 42);
        IStep<int> source = (Result<int>)Error<object>(fallback);

        Assert.Equal(42, (await Execute(source.OrElse(fallback))).Value);
        AssertFailure(await Execute(source.OrElse(error => error)), fallback, typeof(object));
        AssertFailure(await Execute(source.MapError(error => error)), fallback, typeof(object));
    }

    [Fact]
    public async Task OrElse_Should_ReturnAnOkValue_When_TheMatchedErrorIsAStruct()
    {
        IStep<int> source = (Result<int>)Error(new PlainHandlerCode(12));
        var fluent = source.OrElse(error =>
            error switch
            {
                PlainHandlerCode code => Ok(code.Value),
                _ => error
            }
        );

        Assert.Equal(12, (await Execute(fluent)).Value);
        await AssertGenerated(
            new PlainHandlerRecover(12),
            PlainHandlerRecover.Plan,
            result => Assert.Equal(12, result.Value));
    }

    [Fact]
    public async Task OrElse_Should_RunTheStepSelectedByAnExpressionLambda()
    {
        IStep<int> source = (Result<int>)Error(new PlainHandlerMissing(1));
        var child = PlainHandlerValue(42);

        Assert.Equal(42, (await Execute(source.OrElse(_ => child))).Value);
        await AssertGenerated(
            new PlainHandlerRecoverStep(42),
            PlainHandlerRecoverStep.Plan,
            result => Assert.Equal(42, result.Value));
    }

    [Fact]
    public async Task OrElse_Should_UseTheReplacementFailure_When_TheHandlerReturnsError()
    {
        IStep<int> source = (Result<int>)Error(new PlainHandlerMissing(1));
        var replacement = new PlainHandlerMissing(2);
        var result = await Execute(source.OrElse(_ => Error<PlainHandlerBase>(replacement)));

        AssertFailure(result, replacement, typeof(PlainHandlerBase));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrElse_Should_PreserveTheTag_When_TheHandlerReturnsTheOriginalError(bool wrap)
    {
        var payload = new PlainHandlerMissing(1);
        IStep<int> source = (Result<int>)Error<PlainHandlerBase>(payload);
        var step = source.OrElse(error =>
            error switch
            {
                _ => wrap ? (object)Error(error) : error
            }
        );

        Check(await Execute(step));
        if (wrap)
        {
            await AssertGenerated(new PlainHandlerOrElseWrap(payload), PlainHandlerOrElseWrap.Plan, Check);
        }
        else
        {
            await AssertGenerated(new PlainHandlerPassOrElse(payload), PlainHandlerPassOrElse.Plan, Check);
        }

        void Check(Result<int> result) => AssertFailure(result, payload, typeof(PlainHandlerBase));
    }

    [Fact]
    public async Task OrElse_Should_PreserveTheTag_When_TheHandlerReturnsATypedAliasOfTheError()
    {
        var payload = new PlainHandlerMissing(1);
        IStep<int> source = (Result<int>)Error<PlainHandlerBase>(payload);
        var step = source.OrElse(error =>
            error switch
            {
                PlainHandlerMissing missing => missing,
                _ => error
            }
        );

        Check(await Execute(step));
        await AssertGenerated(new PlainHandlerOrElseAlias(payload), PlainHandlerOrElseAlias.Plan, Check);

        void Check(Result<int> result) => AssertFailure(result, payload, typeof(PlainHandlerBase));
    }

    [Fact]
    public async Task MapError_Should_PreserveTheTag_When_TheSelectorReturnsATypedAliasOfTheError()
    {
        var payload = new PlainHandlerMissing(1);
        IStep<int> source = (Result<int>)Error<PlainHandlerBase>(payload);
        var step = source.MapError(error =>
            error switch
            {
                PlainHandlerMissing missing => missing,
                _ => error
            }
        );

        Check(await Execute(step));
        await AssertGenerated(new PlainHandlerMapAliasOfError(payload), PlainHandlerMapAliasOfError.Plan, Check);

        void Check(Result<int> result) => AssertFailure(result, payload, typeof(PlainHandlerBase));
    }

    [Fact]
    public async Task OrElse_Should_PreserveTheTag_When_TheHandlerReturnsTheErrorBoxedAsObject()
    {
        var payload = new PlainHandlerMissing(1);
        IStep<int> source = (Result<int>)Error<PlainHandlerBase>(payload);
        var step = source.OrElse(error =>
            error switch
            {
                PlainHandlerMissing missing => (object)missing,
                _ => (object)error
            }
        );

        Check(await Execute(step));
        await AssertGenerated(new PlainHandlerOrElseBoxedAlias(payload), PlainHandlerOrElseBoxedAlias.Plan, Check);

        void Check(Result<int> result) => AssertFailure(result, payload, typeof(PlainHandlerBase));
    }

    [Fact]
    public async Task MapError_Should_PreserveTheTag_When_TheSelectorReturnsTheErrorBoxedAsObject()
    {
        var payload = new PlainHandlerMissing(1);
        IStep<int> source = (Result<int>)Error<PlainHandlerBase>(payload);
        var step = source.MapError(error =>
            error switch
            {
                PlainHandlerMissing missing => (object)missing,
                _ => (object)error
            }
        );

        Check(await Execute(step));
        await AssertGenerated(new PlainHandlerMapBoxedAlias(payload), PlainHandlerMapBoxedAlias.Plan, Check);

        void Check(Result<int> result) => AssertFailure(result, payload, typeof(PlainHandlerBase));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public async Task OrElse_Should_PreserveTheTag_When_TheAliasIsCombinedWithAndPatterns(int id)
    {
        var payload = new PlainHandlerMissing(id);
        IStep<int> source = (Result<int>)Error<PlainHandlerBase>(payload);
        var step = source.OrElse(error =>
            error switch
            {
                PlainHandlerMissing missing and not null when missing.Id > 0 => missing,
                _ => Ok(3)
            }
        );

        Check(await Execute(step));
        await AssertGenerated(new PlainHandlerOrElseAndAlias(payload), PlainHandlerOrElseAndAlias.Plan, Check);

        void Check(Result<int> result)
        {
            if (id > 0)
            {
                AssertFailure(result, payload, typeof(PlainHandlerBase));
            }
            else
            {
                Assert.Equal(3, result.Value);
            }
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public async Task OrElse_Should_SwitchOnATypedAlias_When_TheArmReadsTheErrorsData(int id, bool returnsAlias)
    {
        var payload = new PlainHandlerMissing(id);
        IStep<int> source = (Result<int>)Error<PlainHandlerBase>(payload);
        var fluent = returnsAlias
            ? source.OrElse(error =>
                error switch
                {
                    PlainHandlerMissing missing => missing switch
                    {
                        { Id: 1 } => missing,
                        _ => Ok(1)
                    },
                    _ => error
                }
            )
            : source.OrElse(error =>
                error switch
                {
                    PlainHandlerMissing missing => missing switch
                    {
                        { Id: 1 } => Ok(2),
                        _ => Ok(1)
                    },
                    _ => error
                }
            );

        Check(await Execute(fluent));
        if (returnsAlias)
        {
            await AssertGenerated(
                new PlainHandlerOrElseNestedAlias(payload),
                PlainHandlerOrElseNestedAlias.Plan,
                Check);
        }
        else
        {
            await AssertGenerated(
                new PlainHandlerOrElseNestedValue(payload),
                PlainHandlerOrElseNestedValue.Plan,
                Check);
        }

        void Check(Result<int> result)
        {
            if (id == 1 && returnsAlias)
            {
                AssertFailure(result, payload, typeof(PlainHandlerBase));
            }
            else
            {
                Assert.Equal(id == 1 && !returnsAlias ? 2 : 1, result.Value);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MapError_Should_SwitchOnATypedAlias_When_TheArmReadsTheErrorsData(int id)
    {
        var payload = new PlainHandlerMissing(id);
        IStep<int> source = (Result<int>)Error<PlainHandlerBase>(payload);
        var fluent = source.MapError(error =>
            error switch
            {
                PlainHandlerMissing missing => missing switch
                {
                    { Id: 1 } => Error(new PlainHandlerRejected(1)),
                    _ => Error(missing)
                },
                _ => error
            }
        );

        Check(await Execute(fluent));
        await AssertGenerated(new PlainHandlerMapNestedAlias(payload), PlainHandlerMapNestedAlias.Plan, Check);

        void Check(Result<int> result)
        {
            if (id == 1)
            {
                AssertEqualFailure(result, new PlainHandlerRejected(1), typeof(PlainHandlerRejected));
            }
            else
            {
                AssertFailure(result, payload, typeof(PlainHandlerBase));
            }
        }
    }

    [Fact]
    public async Task OrElse_Should_UseTheNewError_When_AnArmReturnsErrorOfANewValue()
    {
        var expected = new PlainHandlerRejected(1);
        IStep<int> source = (Result<int>)Error(new PlainHandlerMissing(1));

        Check(await Execute(source.OrElse(_ => Error(new PlainHandlerRejected(1)))));
        await AssertGenerated(new PlainHandlerOrElseNew(1), PlainHandlerOrElseNew.Plan, Check);

        void Check(Result<int> result) => AssertEqualFailure(result, expected, typeof(PlainHandlerRejected));
    }

    [Fact]
    public async Task OrElse_Should_UseTheExplicitTag_When_AnArmReturnsErrorOfABaseType()
    {
        var expected = new PlainHandlerMissing(9);
        IStep<int> source = (Result<int>)Error(new PlainHandlerCode(1));

        Check(await Execute(source.OrElse(_ => Error<PlainHandlerBase>(new PlainHandlerMissing(9)))));
        await AssertGenerated(new PlainHandlerOrElseTagged(1), PlainHandlerOrElseTagged.Plan, Check);

        void Check(Result<int> result) => AssertEqualFailure(result, expected, typeof(PlainHandlerBase));
    }

    [Fact]
    public async Task OrElse_Should_MixRecoveryAndErrorArms_When_TheHandlerSwitches()
    {
        await AssertGenerated(
            new PlainHandlerOrElseMixed(new PlainHandlerMissing(1)),
            PlainHandlerOrElseMixed.Plan,
            result => Assert.Equal(5, result.Value));
        await AssertGenerated(
            new PlainHandlerOrElseMixed(new PlainHandlerBase()),
            PlainHandlerOrElseMixed.Plan,
            result => AssertEqualFailure(result, new PlainHandlerRejected(2), typeof(PlainHandlerRejected)));
    }

    [Fact]
    public async Task MapError_Should_UseTheNewError_When_AnArmReturnsErrorOfANewValue()
    {
        var expected = new PlainHandlerRejected(1);
        IStep<int> source = (Result<int>)Error(new PlainHandlerMissing(1));

        Check(await Execute(source.MapError(_ => Error(new PlainHandlerRejected(1)))));
        await AssertGenerated(new PlainHandlerMapNew(1), PlainHandlerMapNew.Plan, Check);

        void Check(Result<int> result) => AssertEqualFailure(result, expected, typeof(PlainHandlerRejected));
    }

    [Fact]
    public async Task MapError_Should_UseTheExplicitTag_When_AnArmReturnsErrorOfABaseType()
    {
        var expected = new PlainHandlerMissing(9);
        IStep<int> source = (Result<int>)Error(new PlainHandlerCode(1));

        Check(await Execute(source.MapError(_ => Error<PlainHandlerBase>(new PlainHandlerMissing(9)))));
        await AssertGenerated(new PlainHandlerMapTagged(1), PlainHandlerMapTagged.Plan, Check);

        void Check(Result<int> result) => AssertEqualFailure(result, expected, typeof(PlainHandlerBase));
    }

    [Fact]
    public async Task MapError_Should_MixPassThroughAndNewErrors_When_TheSelectorSwitches()
    {
        var payload = new PlainHandlerMissing(1);
        await AssertGenerated(
            new PlainHandlerMapMixed(payload),
            PlainHandlerMapMixed.Plan,
            result => AssertFailure(result, payload, typeof(PlainHandlerBase)));
        await AssertGenerated(
            new PlainHandlerMapMixed(new PlainHandlerBase()),
            PlainHandlerMapMixed.Plan,
            result => AssertEqualFailure(result, new PlainHandlerRejected(3), typeof(PlainHandlerRejected)));
    }

    [Fact]
    public async Task OrElse_Should_ReportFoam924_When_TheHandlerReturnsAStepOfAnotherResultType()
    {
        IStep<int> source = (Result<int>)Error(new PlainHandlerMissing(1));
        static object WrongResult(object _) => Ok("not an int");
        var step = source.OrElse(WrongResult);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Execute(step));
        Assert.Equal("FOAM924", error.Data["foam.code"]);
    }

    [Fact]
    public async Task MapError_Should_UseTheNewStructError_When_TheSelectorIsAnExpressionLambda()
    {
        IStep<int> source = (Result<int>)Error(new PlainHandlerMissing(1));
        var expected = new PlainHandlerCode(2);
        var step = source.MapError(_ => expected);

        Check(await Execute(step));
        await AssertGenerated(new PlainHandlerMap(1), PlainHandlerMap.Plan, Check);

        void Check(Result<int> result)
        {
            Assert.Equal(expected, Assert.IsType<PlainHandlerCode>(result.Error.Value));
            Assert.Equal(typeof(PlainHandlerCode), result.Error.Type);
        }
    }

    [Fact]
    public async Task MapError_Should_UseTheReplacementTag_When_TheSelectorReturnsError()
    {
        IStep<int> source = (Result<int>)Error(new PlainHandlerMissing(1));
        var replacement = new PlainHandlerMissing(2);
        var failure = Error<PlainHandlerBase>(replacement);

        Check(await Execute(source.MapError(_ => failure)));
        // An opaque Failure value keeps its explicitly selected tag.
        await AssertGenerated(
            new PlainHandlerMapOpaque(new PlainHandlerMissing(1), failure),
            PlainHandlerMapOpaque.Plan,
            Check);

        void Check(Result<int> result) => AssertFailure(result, replacement, typeof(PlainHandlerBase));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapError_Should_PreserveTheTag_When_TheSelectorReturnsTheOriginalError(bool wrap)
    {
        var payload = new PlainHandlerMissing(1);
        IStep<int> source = (Result<int>)Error<PlainHandlerBase>(payload);
        var step = source.MapError(error =>
            error switch
            {
                _ => wrap ? (object)Error(error) : error
            }
        );

        Check(await Execute(step));
        if (wrap)
        {
            await AssertGenerated(new PlainHandlerMapWrap(payload), PlainHandlerMapWrap.Plan, Check);
        }
        else
        {
            await AssertGenerated(new PlainHandlerPassMap(payload), PlainHandlerPassMap.Plan, Check);
        }

        object opaque = wrap ? Error(payload) : payload;
        await AssertGenerated(new PlainHandlerMapOpaque(payload, opaque), PlainHandlerMapOpaque.Plan, Check);

        void Check(Result<int> result) => AssertFailure(result, payload, typeof(PlainHandlerBase));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapError_Should_ProjectBothTags_When_ASealedReplacementCanAliasTheOriginal(bool alias)
    {
        var payload = new PlainHandlerMissing(1);
        var replacement = alias ? payload : new PlainHandlerMissing(1);
        var step = new PlainHandlerMapAlias(payload, replacement);

        await AssertGenerated(
            step,
            PlainHandlerMapAlias.Plan,
            result =>
            {
                AssertFailure(result, replacement, alias ? typeof(PlainHandlerBase) : typeof(PlainHandlerMissing));
                Assert.Same(
                    replacement,
                    (
                        (PlainHandlerMapAlias.Error.IUnionMembers)
                            PlainHandlerMapAlias.Result.From(result.Error).Error).Value);
            });
        Assert.Throws<InvalidOperationException>(() => PlainHandlerMapAlias.Result.From(Error<object>(payload)));
    }

    [Fact]
    public async Task MapError_Should_DeclareOnlyTheReplacement_When_TheSelectorCreatesAFreshError()
    {
        var payload = new PlainHandlerMissing(1);
        var step = new PlainHandlerMapFresh(payload);

        await AssertGenerated(
            step,
            PlainHandlerMapFresh.Plan,
            result =>
            {
                Assert.Equal(typeof(PlainHandlerMissing), result.Error.Type);
                Assert.Equal(payload, result.Error.Value);
                Assert.NotSame(payload, result.Error.Value);
                Assert.Same(
                    result.Error.Value,
                    (
                        (PlainHandlerMapFresh.Error.IUnionMembers)
                            PlainHandlerMapFresh.Result.From(result.Error).Error).Value);
            });
        Assert.Throws<InvalidOperationException>(() =>
            PlainHandlerMapFresh.Result.From(Error<PlainHandlerBase>(payload))
        );
    }

    [Fact]
    public async Task MapError_Should_PreserveTheBoxedError_When_ASelectorReturnsIt()
    {
        object payload = new PlainHandlerCode(42);
        IStep<int> source = (Result<int>)Error<object>(payload);

        foreach (var step in new[] { source.MapError(error => error), source.OrElse(error => Error(error)) })
        {
            AssertFailure(await Execute(step), payload, typeof(object));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapError_Should_ReportFoam925_When_TheSelectorReturnsAStep(bool differentResultType)
    {
        object selected = differentResultType ? (object)Ok("not an int") : Ok(7);
        var payload = new PlainHandlerMissing(1);
        IStep<int> source = (Result<int>)Error<PlainHandlerBase>(payload);
        var generated = new PlainHandlerMapOpaque(payload, selected);
        var plan = PlainHandlerMapOpaque.Plan;
        Assert.True(plan.Root.HasCompiledMethod);

        foreach (
            var run in new Func<ValueTask<Result<int>>>[]
            {
                () => Execute(source.MapError(_ => selected)),
                () => StepRuntime.Default.ExecuteAsync(plan, generated, default),
                () => StepRuntime.Default.ExecuteAsync(plan.WithoutCompiledMethods(), generated, default)
            })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await run());
            Assert.Equal("FOAM925", error.Data["foam.code"]);
        }
    }

    [Fact]
    public async Task MapError_Should_DropTheStructTag_When_TheArmReturnsAnUnrelatedSealedClass()
    {
        var replacement = new PlainHandlerMissing(2);
        var step = new PlainHandlerStructToSealed(replacement);

        await AssertGenerated(
            step,
            PlainHandlerStructToSealed.Plan,
            result =>
            {
                AssertFailure(result, replacement, typeof(PlainHandlerMissing));
                var projected = PlainHandlerStructToSealed.Result.From(result.Error).Error switch
                {
                    PlainHandlerMissing missing => missing
                };
                Assert.Same(replacement, projected);
            });
        Assert.Throws<InvalidOperationException>(() =>
            PlainHandlerStructToSealed.Result.From(Error(new PlainHandlerCode(1)))
        );
    }

    [Fact]
    public async Task MapError_Should_DropTheStructTag_When_ItDoesNotImplementTheArmInterface()
    {
        var replacement = new PlainHandlerBoth();
        var step = new PlainHandlerStructToInterface(replacement);

        await AssertGenerated(
            step,
            PlainHandlerStructToInterface.Plan,
            result =>
            {
                AssertFailure(result, replacement, typeof(PlainHandlerBoth));
                var projected = PlainHandlerStructToInterface.Result.From(result.Error).Error switch
                {
                    IPlainHandlerRight right => right
                };
                Assert.Same(replacement, projected);
            });
        Assert.Throws<InvalidOperationException>(() =>
            PlainHandlerStructToInterface.Result.From(Error(new PlainHandlerCode(1)))
        );
    }

    [Fact]
    public async Task MapError_Should_DropTheInterfaceTag_When_TheSealedArmTypeDoesNotImplementIt()
    {
        var source = new PlainHandlerBoth();
        var replacement = new PlainHandlerMissing(2);
        var step = new PlainHandlerInterfaceToDisjointSealed(source, replacement);

        await AssertGenerated(
            step,
            PlainHandlerInterfaceToDisjointSealed.Plan,
            result =>
            {
                AssertFailure(result, replacement, typeof(PlainHandlerMissing));
                var projected = PlainHandlerInterfaceToDisjointSealed.Result.From(result.Error).Error switch
                {
                    PlainHandlerMissing missing => missing
                };
                Assert.Same(replacement, projected);
            });
        Assert.Throws<InvalidOperationException>(() =>
            PlainHandlerInterfaceToDisjointSealed.Result.From(Error<IPlainHandlerLeft>(source))
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapError_Should_KeepTheInterfaceTag_When_TheSealedArmTypeImplementsIt(bool alias)
    {
        var source = new PlainHandlerBoth();
        var selected = alias ? source : new PlainHandlerBoth();
        var step = new PlainHandlerInterfaceToSealed(source, selected);

        await AssertGenerated(
            step,
            PlainHandlerInterfaceToSealed.Plan,
            result =>
            {
                AssertFailure(result, selected, alias ? typeof(IPlainHandlerLeft) : typeof(PlainHandlerBoth));
                object projected = PlainHandlerInterfaceToSealed.Result.From(result.Error).Error switch
                {
                    PlainHandlerBoth both => both,
                    IPlainHandlerLeft left => left
                };
                Assert.Same(selected, projected);
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapError_Should_KeepTheInterfaceTag_When_AClassArmCanShareASubtype(bool alias)
    {
        var source = new PlainHandlerBoth();
        var selected = alias ? source : new PlainHandlerOpenClass();
        var step = new PlainHandlerInterfaceToClass(source, selected);

        await AssertGenerated(
            step,
            PlainHandlerInterfaceToClass.Plan,
            result =>
            {
                AssertFailure(result, selected, alias ? typeof(IPlainHandlerLeft) : typeof(PlainHandlerOpenClass));
                var projectedSourceTag = PlainHandlerInterfaceToClass.Result.From(result.Error).Error switch
                {
                    IPlainHandlerLeft => true,
                    PlainHandlerOpenClass => false
                };
                Assert.Equal(alias, projectedSourceTag);
                Assert.Same(
                    selected,
                    (
                        (PlainHandlerInterfaceToClass.Error.IUnionMembers)
                            PlainHandlerInterfaceToClass.Result.From(result.Error).Error).Value);
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapError_Should_KeepTheInterfaceTag_When_TheInterfacesCanShareABox(bool alias)
    {
        IPlainHandlerLeft source = new PlainHandlerBothCode();
        var selected = alias ? (IPlainHandlerRight)source : new PlainHandlerBothCode();
        var step = new PlainHandlerInterfaceToInterface(source, selected);

        await AssertGenerated(
            step,
            PlainHandlerInterfaceToInterface.Plan,
            result =>
            {
                AssertFailure(result, selected, alias ? typeof(IPlainHandlerLeft) : typeof(PlainHandlerBothCode));
                object projected = PlainHandlerInterfaceToInterface.Result.From(result.Error).Error switch
                {
                    IPlainHandlerLeft left => left,
                    IPlainHandlerRight right => right
                };
                Assert.Same(selected, projected);
            });
    }

    [Fact]
    public async Task MapError_Should_KeepTheStructTag_When_TheBoxImplementsAVariantInterface()
    {
        IPlainHandlerView<string> box = new PlainHandlerCovariantCode(2);
        var step = new PlainHandlerStructToVariantInterface(box);

        await AssertGenerated(
            step,
            PlainHandlerStructToVariantInterface.Plan,
            result =>
            {
                AssertFailure(result, box, typeof(PlainHandlerCovariantCode));
                var projected = PlainHandlerStructToVariantInterface.Result.From(result.Error).Error switch
                {
                    PlainHandlerCovariantCode code => code.Value,
                    IPlainHandlerView<object> => -1
                };
                Assert.Equal(2, projected);
            });
    }

    [Fact]
    public async Task MapError_Should_KeepTheStructTag_When_TheArmTypeIsValueType()
    {
        var contract =
            Assert.IsType<StepContractAttribute>(
                Assert.Single(
                    typeof(PlainHandlerStructToValueType).GetCustomAttributes(
                        typeof(StepContractAttribute),
                        inherit: false)));
        Assert.True(contract.HasOpenErrors);
        Assert.Contains(typeof(PlainHandlerCode), contract.Errors);
        Assert.Contains(typeof(ValueType), contract.Errors);
        Assert.Equal(typeof(ValueType), Assert.Single(contract.RuntimeTagBounds));

        ValueType box = new PlainHandlerCode(2);
        await AssertGenerated(
            new PlainHandlerStructToValueType(box),
            PlainHandlerStructToValueType.Plan,
            result => AssertFailure(result, box, typeof(PlainHandlerCode)));
    }

    [Fact]
    public async Task MapError_Should_KeepTheWrappedTag_When_AnOpaqueValueTypeContainsAFailure()
    {
        var payload = new PlainHandlerMissing(7);
        ValueType box = Error(payload);
        await AssertGenerated(
            new PlainHandlerStructToValueType(box),
            PlainHandlerStructToValueType.Plan,
            result => AssertFailure(result, payload, typeof(PlainHandlerMissing)));
        await AssertGenerated(
            new PlainHandlerRecoverValueType(box),
            PlainHandlerRecoverValueType.Plan,
            result => Assert.Equal(7, result.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapError_Should_ClassifyACapturedOuterError_When_TheSelectorReturnsItDirectly(bool sharePayload)
    {
        var outerPayload = new PlainHandlerMissing(2);
        var innerPayload = sharePayload ? outerPayload : new PlainHandlerMissing(3);
        var fluent = PlainHandlerSource(outerPayload)
            .OrElse(outer => PlainHandlerSource(innerPayload).MapError(_ => outer));
        var step = new PlainHandlerMapCapturedError(outerPayload, innerPayload);

        Check(await Execute(fluent));
        await AssertGenerated(step, PlainHandlerMapCapturedError.Plan, Check);

        void Check(Result<int> result)
        {
            AssertFailure(result, outerPayload, sharePayload ? typeof(PlainHandlerBase) : typeof(PlainHandlerMissing));
            Assert.Same(
                outerPayload,
                (
                    (PlainHandlerMapCapturedError.Error.IUnionMembers)
                        PlainHandlerMapCapturedError.Result.From(result.Error).Error).Value);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task MapError_Should_UseTheInnerTagOnlyForPassThrough(bool useOuter, bool sharePayload)
    {
        var outerPayload = new PlainHandlerMissing(2);
        var innerPayload = sharePayload ? outerPayload : new PlainHandlerMissing(3);
        var fluent = PlainHandlerSource(outerPayload)
            .OrElse(outer => PlainHandlerSource(innerPayload).MapError(inner => useOuter ? outer : inner));
        var step = new PlainHandlerChooseCapturedError(outerPayload, innerPayload, useOuter);

        Check(await Execute(fluent));
        await AssertGenerated(step, PlainHandlerChooseCapturedError.Plan, Check);

        void Check(Result<int> result)
        {
            var expectedPayload = useOuter ? outerPayload : innerPayload;
            AssertFailure(
                result,
                expectedPayload,
                useOuter && !sharePayload ? typeof(PlainHandlerMissing) : typeof(PlainHandlerBase));
            Assert.Same(
                expectedPayload,
                (
                    (PlainHandlerChooseCapturedError.Error.IUnionMembers)
                        PlainHandlerChooseCapturedError.Result.From(result.Error).Error).Value);
        }
    }

    [Fact]
    public async Task MapError_Should_KeepTheEnumTag_When_TheArmTypeIsEnum()
    {
        Enum box = PlainHandlerStatus.Missing;
        var step = new PlainHandlerEnumToEnum(box);

        await AssertGenerated(
            step,
            PlainHandlerEnumToEnum.Plan,
            result =>
            {
                AssertFailure(result, box, typeof(PlainHandlerStatus));
                var projected = PlainHandlerEnumToEnum.Result.From(result.Error).Error switch
                {
                    PlainHandlerStatus status => status,
                    Enum => throw new InvalidOperationException("Expected the exact enum case")
                };
                Assert.Equal(PlainHandlerStatus.Missing, projected);
            });
    }

    [Fact]
    public async Task MapError_Should_KeepTheStructTag_When_TheArmTypeIsObject()
    {
        // An object arm is open, so a caller still needs a catch-all for other payloads.
        var contract = Assert.Single(
            typeof(PlainHandlerStructToObject).GetCustomAttributes(typeof(StepContractAttribute), inherit: false));
        var metadata = Assert.IsType<StepContractAttribute>(contract);
        Assert.Equal(typeof(PlainHandlerCode), Assert.Single(metadata.Errors));
        Assert.True(metadata.HasOpenErrors);

        object box = new PlainHandlerCode(2);
        await AssertGenerated(
            new PlainHandlerStructToObject(box),
            PlainHandlerStructToObject.Plan,
            result =>
            {
                AssertFailure(result, box, typeof(PlainHandlerCode));
                Assert.Equal(2, ReadCode(result));
            });
        await AssertGenerated(
            new PlainHandlerStructToObject(new PlainHandlerMissing(3)),
            PlainHandlerStructToObject.Plan,
            result => Assert.Null(ReadCode(result)));

        static int? ReadCode(Result<int> result)
            => result.Error.Value switch
            {
                PlainHandlerCode code => code.Value,
                _ => null
            };
    }

    private ValueTask<Result<int>> Execute(IStep<int> step)
        => _executor.ExecuteAsync(step, TestContext.Current.CancellationToken);

    private static void AssertFailure(Result<int> result, object payload, Type declaredType)
    {
        Assert.False(result.IsOk);
        Assert.Same(payload, result.Error.Value);
        Assert.Equal(declaredType, result.Error.Type);
    }

    private static void AssertEqualFailure(Result<int> result, object payload, Type declaredType)
    {
        Assert.False(result.IsOk);
        Assert.Equal(payload, result.Error.Value);
        Assert.Equal(declaredType, result.Error.Type);
    }

    private static async Task AssertGenerated<TRoot>(TRoot root, Plan<TRoot, int> plan, Action<Result<int>> check)
        where TRoot : IStep<int>
    {
        Assert.True(plan.Root.HasCompiledMethod);
        check(await StepRuntime.Default.ExecuteAsync(plan, root, default));
        check(await StepRuntime.Default.ExecuteAsync(plan.WithoutCompiledMethods(), root, default));
    }

    private sealed record CancelBeforeFailure(CancellationTokenSource Cancellation) : IStep<int>
    {
        private static readonly Plan<CancelBeforeFailure, int> s_plan = new(
            PlanNode.LeafAsync<CancelBeforeFailure, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context)
        {
            Cancellation.Cancel();
            return new((Result<int>)Error(new PlainHandlerMissing(1)));
        }
    }

    private sealed record PlanOnlyChild(Func<int> Visit) : IStep<int>
    {
        private static readonly Plan<PlanOnlyChild, int> s_plan = new(
            PlanNode.LeafAsync<PlanOnlyChild, int>(
                static (ref child, _) => new(Ok(child.Visit())),
                CallContract.Empty,
                [],
                isSynchronous: true));

        public IPlan<int> Plan => s_plan;

        public ValueTask<Result<int>> RunAsync(StepContext context) => throw new NotSupportedException();
    }
}

internal record PlainHandlerBase;

internal sealed record PlainHandlerMissing(int Id) : PlainHandlerBase;

internal readonly record struct PlainHandlerCode(int Value);

internal sealed record PlainHandlerRejected(int Id);

internal static partial class HandlerSteps
{
    [Step]
    internal sealed partial record PlainHandlerSource(PlainHandlerBase Payload)
    {
        private Result<int> Execute() => Error<PlainHandlerBase>(Payload);
    }

    [Step]
    internal sealed partial record PlainHandlerCodeSource(int Value)
    {
        private Result<int> Execute() => Error(new PlainHandlerCode(Value));
    }

    [Step]
    internal sealed partial record PlainHandlerValue(int Value)
    {
        private int Execute() => Value;
    }
}

[Step]
internal sealed partial record PlainHandlerRecover(int Value)
{
    private IStep<int> Execute()
        => PlainHandlerCodeSource(Value)
            .OrElse(error =>
                error switch
                {
                    PlainHandlerCode code => Ok(code.Value)
                }
            );
}

[Step]
internal sealed partial record PlainHandlerRecoverStep(int Value)
{
    private IStep<int> Execute() => PlainHandlerCodeSource(Value).OrElse(_ => PlainHandlerValue(Value));
}

[Step]
internal sealed partial record PlainHandlerPassOrElse(PlainHandlerBase Payload)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Payload)
            .OrElse(error =>
                error switch
                {
                    _ => error
                }
            );
}

[Step]
internal sealed partial record PlainHandlerPassMap(PlainHandlerBase Payload)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Payload)
            .MapError(error =>
                error switch
                {
                    _ => error
                }
            );
}

[Step]
internal sealed partial record PlainHandlerOrElseWrap(PlainHandlerBase Payload)
{
    private IStep<int> Execute() => PlainHandlerSource(Payload).OrElse(error => Error(error));
}

[Step]
internal sealed partial record PlainHandlerOrElseNew(int Value)
{
    private IStep<int> Execute() => PlainHandlerCodeSource(Value).OrElse(_ => Error(new PlainHandlerRejected(Value)));
}

[Step]
internal sealed partial record PlainHandlerOrElseTagged(int Value)
{
    private IStep<int> Execute()
        => PlainHandlerCodeSource(Value).OrElse(_ => Error<PlainHandlerBase>(new PlainHandlerMissing(9)));
}

[Step]
internal sealed partial record PlainHandlerOrElseMixed(PlainHandlerBase Payload)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Payload)
            .OrElse(error =>
                error switch
                {
                    PlainHandlerMissing => Ok(5),
                    _ => Error(new PlainHandlerRejected(2))
                }
            );
}

[Step]
internal sealed partial record PlainHandlerOrElseAlias(PlainHandlerBase Payload)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Payload)
            .OrElse(error =>
                error switch
                {
                    PlainHandlerMissing missing => missing,
                    _ => error
                }
            );
}

[Step]
internal sealed partial record PlainHandlerMapAliasOfError(PlainHandlerBase Payload)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Payload)
            .MapError(error =>
                error switch
                {
                    PlainHandlerMissing missing => missing,
                    _ => error
                }
            );
}

[Step]
internal sealed partial record PlainHandlerOrElseBoxedAlias(PlainHandlerBase Payload)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Payload)
            .OrElse(error =>
                error switch
                {
                    PlainHandlerMissing missing => (object)missing,
                    _ => (object)error
                }
            );
}

[Step]
internal sealed partial record PlainHandlerMapBoxedAlias(PlainHandlerBase Payload)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Payload)
            .MapError(error =>
                error switch
                {
                    PlainHandlerMissing missing => (object)missing,
                    _ => (object)error
                }
            );
}

[Step]
internal sealed partial record PlainHandlerOrElseAndAlias(PlainHandlerBase Payload)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Payload)
            .OrElse(error =>
                error switch
                {
                    PlainHandlerMissing missing and not null when missing.Id > 0 => missing,
                    _ => Ok(3)
                }
            );
}

[Step]
internal sealed partial record PlainHandlerOrElseNestedValue(PlainHandlerBase Payload)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Payload)
            .OrElse(error =>
                error switch
                {
                    PlainHandlerMissing missing => missing switch
                    {
                        { Id: 1 } => Ok(2),
                        _ => Ok(1)
                    },
                    _ => error
                }
            );
}

[Step]
internal sealed partial record PlainHandlerOrElseNestedAlias(PlainHandlerBase Payload)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Payload)
            .OrElse(error =>
                error switch
                {
                    PlainHandlerMissing missing => missing switch
                    {
                        { Id: 1 } => missing,
                        _ => Ok(1)
                    },
                    _ => error
                }
            );
}

[Step]
internal sealed partial record PlainHandlerMapNestedAlias(PlainHandlerBase Payload)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Payload)
            .MapError(error =>
                error switch
                {
                    PlainHandlerMissing missing => missing switch
                    {
                        { Id: 1 } => Error(new PlainHandlerRejected(1)),
                        _ => Error(missing)
                    },
                    _ => error
                }
            );
}

[Step]
internal sealed partial record PlainHandlerMapWrap(PlainHandlerBase Payload)
{
    private IStep<int> Execute() => PlainHandlerSource(Payload).MapError(error => Error(error));
}

[Step]
internal sealed partial record PlainHandlerMapNew(int Value)
{
    private IStep<int> Execute() => PlainHandlerCodeSource(Value).MapError(_ => Error(new PlainHandlerRejected(Value)));
}

[Step]
internal sealed partial record PlainHandlerMapTagged(int Value)
{
    private IStep<int> Execute()
        => PlainHandlerCodeSource(Value).MapError(_ => Error<PlainHandlerBase>(new PlainHandlerMissing(9)));
}

[Step]
internal sealed partial record PlainHandlerMapMixed(PlainHandlerBase Payload)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Payload)
            .MapError(error =>
                error switch
                {
                    PlainHandlerMissing => Error(error),
                    _ => Error(new PlainHandlerRejected(3))
                }
            );
}

[Step]
internal sealed partial record PlainHandlerMap(int Value)
{
    private IStep<int> Execute() => PlainHandlerCodeSource(Value).MapError(_ => new PlainHandlerCode(Value + 1));
}

[Step]
internal sealed partial record PlainHandlerMapAlias(PlainHandlerMissing Payload, PlainHandlerMissing Selected)
{
    private IStep<int> Execute() => PlainHandlerSource(Payload).MapError(_ => Selected);
}

[Step]
internal sealed partial record PlainHandlerMapFresh(PlainHandlerMissing Payload)
{
    private IStep<int> Execute() => PlainHandlerSource(Payload).MapError(_ => new PlainHandlerMissing(Payload.Id));
}

[Step]
internal sealed partial record PlainHandlerMapOpaque(PlainHandlerBase Payload, object Selected)
{
    private IStep<int> Execute() => PlainHandlerSource(Payload).MapError(_ => Selected);
}

internal interface IPlainHandlerLeft;

internal interface IPlainHandlerRight;

internal interface IPlainHandlerView<out T>;

internal class PlainHandlerOpenClass;

internal sealed class PlainHandlerBoth : PlainHandlerOpenClass, IPlainHandlerLeft, IPlainHandlerRight;

internal readonly struct PlainHandlerBothCode : IPlainHandlerLeft, IPlainHandlerRight;

internal readonly record struct PlainHandlerCovariantCode(int Value) : IPlainHandlerView<string>;

internal enum PlainHandlerStatus
{
    Missing
}

internal static partial class HandlerSteps
{
    [Step]
    internal sealed partial record PlainHandlerInterfaceSource(IPlainHandlerLeft Payload)
    {
        private Result<int> Execute() => Error(Payload);
    }

    [Step]
    internal sealed partial record PlainHandlerVariantSource(PlainHandlerCovariantCode Payload)
    {
        private Result<int> Execute() => Error(Payload);
    }

    [Step]
    internal sealed partial record PlainHandlerEnumSource(PlainHandlerStatus Payload)
    {
        private Result<int> Execute() => Error(Payload);
    }
}

[Step]
internal sealed partial record PlainHandlerStructToSealed(PlainHandlerMissing Selected)
{
    private IStep<int> Execute() => PlainHandlerCodeSource(1).MapError(_ => Selected);
}

[Step]
internal sealed partial record PlainHandlerStructToInterface(IPlainHandlerRight Selected)
{
    private IStep<int> Execute() => PlainHandlerCodeSource(1).MapError(_ => Selected);
}

[Step]
internal sealed partial record PlainHandlerInterfaceToDisjointSealed(
    IPlainHandlerLeft Payload,
    PlainHandlerMissing Selected)
{
    private IStep<int> Execute() => PlainHandlerInterfaceSource(Payload).MapError(_ => Selected);
}

[Step]
internal sealed partial record PlainHandlerInterfaceToSealed(IPlainHandlerLeft Payload, PlainHandlerBoth Selected)
{
    private IStep<int> Execute() => PlainHandlerInterfaceSource(Payload).MapError(_ => Selected);
}

[Step]
internal sealed partial record PlainHandlerInterfaceToClass(IPlainHandlerLeft Payload, PlainHandlerOpenClass Selected)
{
    private IStep<int> Execute() => PlainHandlerInterfaceSource(Payload).MapError(_ => Selected);
}

[Step]
internal sealed partial record PlainHandlerInterfaceToInterface(IPlainHandlerLeft Payload, IPlainHandlerRight Selected)
{
    private IStep<int> Execute() => PlainHandlerInterfaceSource(Payload).MapError(_ => Selected);
}

[Step]
internal sealed partial record PlainHandlerStructToVariantInterface(IPlainHandlerView<object> Selected)
{
    private IStep<int> Execute() => PlainHandlerVariantSource(new PlainHandlerCovariantCode(1)).MapError(_ => Selected);
}

[Step]
internal sealed partial record PlainHandlerStructToValueType(ValueType Selected)
{
    private IStep<int> Execute() => PlainHandlerCodeSource(1).MapError(_ => Selected);
}

[Step]
internal sealed partial record PlainHandlerRecoverValueType(ValueType Selected)
{
    private IStep<int> Execute()
        => PlainHandlerCodeSource(1)
            .MapError(_ => Selected)
            .OrElse(error =>
                error switch
                {
                    PlainHandlerMissing missing => Ok(missing.Id),
                    _ => error
                }
            );
}

[Step]
internal sealed partial record PlainHandlerMapCapturedError(PlainHandlerBase Outer, PlainHandlerBase Inner)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Outer).OrElse(outer => PlainHandlerSource(Inner).MapError(_ => outer));
}

[Step]
internal sealed partial record PlainHandlerChooseCapturedError(
    PlainHandlerBase Outer,
    PlainHandlerBase Inner,
    bool UseOuter)
{
    private IStep<int> Execute()
        => PlainHandlerSource(Outer)
            .OrElse(outer => PlainHandlerSource(Inner).MapError(inner => UseOuter ? outer : inner));
}

[Step]
internal sealed partial record PlainHandlerEnumToEnum(Enum Selected)
{
    private IStep<int> Execute() => PlainHandlerEnumSource(PlainHandlerStatus.Missing).MapError(_ => Selected);
}

[Step]
internal sealed partial record PlainHandlerStructToObject(object Selected)
{
    private IStep<int> Execute() => PlainHandlerCodeSource(1).MapError(_ => Selected);
}
