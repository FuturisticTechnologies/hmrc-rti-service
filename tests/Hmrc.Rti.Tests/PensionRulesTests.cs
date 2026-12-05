using Hmrc.Rti.Api.Application.Pension;
using Xunit;

namespace Hmrc.Rti.Tests;

public class PensionRulesTests
{
    [Fact]
    public void RulesAreSelectedByAssessmentDate()
    {
        Assert.Equal(new DateOnly(2025, 4, 6), PensionRules.ForDate(new DateOnly(2026, 4, 5)).EffectiveFrom);
        Assert.Equal(new DateOnly(2026, 4, 6), PensionRules.ForDate(new DateOnly(2026, 4, 6)).EffectiveFrom);
    }

    [Fact]
    public void LaterDatesKeepUsingTheLatestKnownRules()
    {
        Assert.Same(PensionRules.ForDate(new DateOnly(2026, 4, 6)), PensionRules.ForDate(new DateOnly(2035, 1, 1)));
    }

    [Fact]
    public void ADateBeforeTheEarliestRulesIsRefusedRatherThanGuessed()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PensionRules.ForDate(new DateOnly(2025, 4, 5)));
    }

    [Theory]
    [InlineData(PensionPayFrequency.Weekly, 192, 120, 967)]
    [InlineData(PensionPayFrequency.TwoWeekly, 385, 240, 1933)]
    [InlineData(PensionPayFrequency.FourWeekly, 769, 480, 3867)]
    [InlineData(PensionPayFrequency.Monthly, 833, 520, 4189)]
    [InlineData(PensionPayFrequency.Quarterly, 2500, 1560, 12568)]
    [InlineData(PensionPayFrequency.Annually, 10000, 6240, 50270)]
    public void AnnualThresholdsAreScaledToThePayPeriod(
        PensionPayFrequency frequency, decimal trigger, decimal lower, decimal upper)
    {
        var t = PensionRules.ForDate(new DateOnly(2026, 6, 1)).ForPeriod(frequency);

        Assert.Equal(trigger, t.EarningsTrigger);
        Assert.Equal(lower, t.QualifyingLower);
        Assert.Equal(upper, t.QualifyingUpper);
    }

    [Theory]
    [InlineData("monthly", PensionPayFrequency.Monthly)]
    [InlineData("Weekly", PensionPayFrequency.Weekly)]
    [InlineData("four-weekly", PensionPayFrequency.FourWeekly)]
    [InlineData("fortnightly", PensionPayFrequency.TwoWeekly)]
    public void PayFrequencyStringsFromThePayrollApiAreRecognised(string text, PensionPayFrequency expected)
    {
        Assert.Equal(expected, PensionRules.ParseFrequency(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("daily")]
    public void AnUnknownPayFrequencyIsNullNotAGuess(string? text)
    {
        Assert.Null(PensionRules.ParseFrequency(text));
    }
}
