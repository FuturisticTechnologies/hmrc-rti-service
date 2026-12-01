using Hmrc.Rti.Api.Application.Smp;
using Xunit;

namespace Hmrc.Rti.Tests;

public class SmpCalculatorTests
{
    // A Sunday; all 39 weeks fall inside tax year 2025-26.
    private static readonly DateOnly Start = new(2025, 6, 1);

    private static IReadOnlyList<SmpWeek> Schedule(
        decimal awe = 300m, DateOnly? start = null, IReadOnlyList<decimal>? contractual = null) =>
        SmpCalculator.Calculate(new SmpCalculationInput
        {
            SmpStartDate = start ?? Start,
            AverageWeeklyEarnings = awe,
            ContractualWeeklyPay = contractual ?? [],
        });

    [Fact]
    public void The_rate_changes_on_week_seven_and_nowhere_else()
    {
        var weeks = Schedule();

        Assert.Equal(39, weeks.Count);
        Assert.All(weeks.Take(6), w => Assert.Equal(SmpRateBand.Higher, w.Band));
        Assert.All(weeks.Skip(6), w => Assert.Equal(SmpRateBand.Standard, w.Band));

        var change = Assert.Single(weeks, w => w.IsRateChange);
        Assert.Equal(7, change.WeekNumber);
        Assert.Equal(Start.AddDays(42), change.StartDate);
    }

    [Theory]
    [InlineData("300", "270.00", "187.18")] // 90% is above the standard rate: standard rate wins
    [InlineData("200", "180.00", "180.00")] // 90% is below it: 90% wins
    public void Weeks_pay_ninety_percent_then_the_lower_of_the_standard_rate_and_ninety_percent(
        string awe, string higher, string standard)
    {
        var weeks = Schedule(decimal.Parse(awe));

        Assert.All(weeks.Take(6), w => Assert.Equal(decimal.Parse(higher), w.StatutoryAmount));
        Assert.All(weeks.Skip(6), w => Assert.Equal(decimal.Parse(standard), w.StatutoryAmount));
    }

    [Fact]
    public void The_standard_rate_changes_from_the_week_the_new_rate_takes_effect()
    {
        // Week 19 starts Sunday 6 April 2025, the first day of the 2025-26 rate.
        var weeks = Schedule(start: new DateOnly(2024, 12, 1));

        Assert.Equal(184.03m, weeks[17].StatutoryAmount);
        Assert.Equal(new DateOnly(2025, 4, 6), weeks[18].StartDate);
        Assert.Equal(187.18m, weeks[18].StatutoryAmount);
    }

    [Fact]
    public void Contractual_pay_is_inclusive_of_smp_and_the_excess_is_a_top_up()
    {
        var weeks = Schedule(contractual: [300m, 300m, 300m, 300m, 300m, 300m, 100m]);

        Assert.Equal(270.00m, weeks[0].StatutoryAmount);
        Assert.Equal(30.00m, weeks[0].TopUp);
        Assert.Equal(300.00m, weeks[0].TotalPay);

        // Contractual pay below SMP never reduces it.
        Assert.Equal(187.18m, weeks[6].StatutoryAmount);
        Assert.Equal(0m, weeks[6].TopUp);
    }
}
