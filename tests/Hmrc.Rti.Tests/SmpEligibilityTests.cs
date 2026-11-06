using Hmrc.Rti.Api.Application.Smp;
using Xunit;

namespace Hmrc.Rti.Tests;

public class SmpEligibilityTests
{
    // Due Wednesday 17 June 2026 -> EWC starts Sunday 14 June, so the qualifying
    // week starts Sunday 1 March 2026 (tax year 2025-26, LEL 125). Twenty-six
    // weeks ending with it means employment must start on or before 7 Sep 2025.
    private static readonly DateOnly QualifyingWeekStart = new(2026, 3, 1);
    private static readonly DateOnly LatestStart = new(2025, 9, 7);

    private static SmpEligibilityInput Eligible() => new()
    {
        ExpectedDueDate = new DateOnly(2026, 6, 17),
        EmploymentStartDate = new DateOnly(2024, 1, 1),
        AverageWeeklyEarnings = 300m,
    };

    [Fact]
    public void An_employee_who_meets_both_tests_is_eligible_and_the_qualifying_week_is_found()
    {
        var outcome = SmpEligibility.Evaluate(Eligible());

        Assert.True(outcome.IsEligible);
        Assert.Equal(QualifyingWeekStart, outcome.QualifyingWeekStart);
    }

    [Theory]
    [InlineData(0, true)]   // exactly 26 weeks into the qualifying week
    [InlineData(1, false)]  // a day short
    public void Continuous_employment_is_tested_at_the_boundary(int daysAfterLatestStart, bool eligible)
    {
        var outcome = SmpEligibility.Evaluate(
            Eligible() with { EmploymentStartDate = LatestStart.AddDays(daysAfterLatestStart) });

        Assert.Equal(eligible, outcome.IsEligible);
    }

    [Theory]
    [InlineData("125", true)]
    [InlineData("124.99", false)]
    public void Average_weekly_earnings_are_tested_against_the_lower_earnings_limit(string awe, bool eligible)
    {
        var outcome = SmpEligibility.Evaluate(Eligible() with { AverageWeeklyEarnings = decimal.Parse(awe) });

        Assert.Equal(eligible, outcome.IsEligible);
        Assert.Equal(125m, outcome.LowerEarningsLimit);
    }

    [Fact]
    public void An_unconfigured_tax_year_raises_rather_than_guessing()
    {
        // Qualifying week in 2029-30: no rates configured.
        var input = Eligible() with { ExpectedDueDate = new DateOnly(2030, 6, 12) };

        Assert.Throws<InvalidOperationException>(() => SmpEligibility.Evaluate(input));
    }
}
