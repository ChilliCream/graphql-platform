namespace HotChocolate.Fusion.Execution.Results;

public sealed class ResultDataMapperTests
{
    [Theory]
    [InlineData("Mapped", "Mapped", "Mapped")]
    [InlineData("Mapped", "Missing", "Missing")]
    [InlineData("Mapped", "TypeNotApplicable", "TypeNotApplicable")]
    [InlineData("Mapped", "NotApplicable", "NotApplicable")]
    [InlineData("Missing", "Mapped", "Missing")]
    [InlineData("Missing", "Missing", "Missing")]
    [InlineData("Missing", "TypeNotApplicable", "TypeNotApplicable")]
    [InlineData("Missing", "NotApplicable", "NotApplicable")]
    [InlineData("TypeNotApplicable", "Mapped", "TypeNotApplicable")]
    [InlineData("TypeNotApplicable", "Missing", "TypeNotApplicable")]
    [InlineData("TypeNotApplicable", "TypeNotApplicable", "TypeNotApplicable")]
    [InlineData("TypeNotApplicable", "NotApplicable", "NotApplicable")]
    [InlineData("NotApplicable", "Mapped", "NotApplicable")]
    [InlineData("NotApplicable", "Missing", "NotApplicable")]
    [InlineData("NotApplicable", "TypeNotApplicable", "NotApplicable")]
    [InlineData("NotApplicable", "NotApplicable", "NotApplicable")]
    public void Combine_Should_ReturnOutweighingResult_When_TwoResultsAreCombined(
        string first,
        string second,
        string expected)
    {
        // act
        var result = ResultDataMapper.Combine(
            Enum.Parse<RequirementMapResult>(first),
            Enum.Parse<RequirementMapResult>(second));

        // assert
        Assert.Equal(Enum.Parse<RequirementMapResult>(expected), result);
    }
}
