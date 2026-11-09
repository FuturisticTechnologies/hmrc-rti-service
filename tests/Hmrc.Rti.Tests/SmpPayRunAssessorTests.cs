using Hmrc.Rti.Api.Application.Smp;
using Hmrc.Rti.Api.Infrastructure;
using Xunit;

namespace Hmrc.Rti.Tests;

public class SmpPayRunAssessorTests
{
    // SMP starts Sunday 1 June 2025, so week 7 (the rate change) starts 13 July.
    // Due 13 Aug 2025: qualifying week starts 27 April 2025, in 2025-26 (LEL 125).
    private static SmpEmployeeRequest Employee() => new()
    {
        EmployeeNumber = "001",
        ExpectedDueDate = new DateOnly(2025, 8, 13),
        EmploymentStartDate = new DateOnly(2023, 1, 1),
        LeaveStartDate = new DateOnly(2025, 6, 1),
        AverageWeeklyEarnings = 300m,
    };

    private static PayPeriodDto Period(string start, string end) =>
        new() { PeriodStart = DateOnly.Parse(start), PeriodEnd = DateOnly.Parse(end) };

    [Theory]
    [InlineData("2025-06-01", "2025-06-30", "after_period")]
    [InlineData("2025-07-06", "2025-08-05", "in_period")]
    [InlineData("2025-08-06", "2025-09-05", "before_period")]
    public void The_rate_change_is_week_seven_and_is_placed_against_the_pay_period(
        string start, string end, string timing)
    {
        var evidence = SmpPayRunAssessor.Assess(Employee(), Period(start, end));

        Assert.Empty(evidence.Errors);
        Assert.Equal(7, evidence.RateChange!.WeekNumber);
        Assert.Equal(new DateOnly(2025, 7, 13), evidence.RateChange.StartDate);
        Assert.Equal(timing, evidence.RateChange.Timing);
        Assert.Equal(270.00m, evidence.RateChange.HigherAmount);
        Assert.Equal(187.18m, evidence.RateChange.StandardAmount);
    }

    [Fact]
    public void The_evidence_lists_only_the_weeks_in_the_pay_period()
    {
        var evidence = SmpPayRunAssessor.Assess(Employee(), Period("2025-07-06", "2025-08-05"));

        Assert.Equal([6, 7, 8, 9, 10], evidence.Weeks.Select(w => w.WeekNumber));
        Assert.Equal("Higher", evidence.Weeks[0].Band);
        Assert.Equal("Standard", evidence.Weeks[1].Band);
        Assert.True(evidence.Weeks[1].IsRateChange);
    }

    [Fact]
    public void An_ineligible_employee_is_blocked_with_the_reason()
    {
        var evidence = SmpPayRunAssessor.Assess(
            Employee() with { AverageWeeklyEarnings = 50m }, Period("2025-07-06", "2025-08-05"));

        Assert.False(evidence.Eligible);
        Assert.Contains(evidence.Errors, e => e.Contains("lower earnings limit"));
        Assert.Empty(evidence.Weeks);
    }

    [Fact]
    public void A_pay_period_the_smp_does_not_overlap_is_blocked()
    {
        var evidence = SmpPayRunAssessor.Assess(Employee(), Period("2025-04-01", "2025-04-30"));

        Assert.Contains(evidence.Errors, e => e.Contains("does not overlap"));
    }
}
