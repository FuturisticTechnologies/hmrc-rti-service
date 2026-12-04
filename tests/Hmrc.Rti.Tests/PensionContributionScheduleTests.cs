using Hmrc.Rti.Api.Application.Pension;
using Hmrc.Rti.Api.Infrastructure;
using Xunit;

namespace Hmrc.Rti.Tests;

public class PensionContributionScheduleTests
{
    [Fact]
    public void ScheduleTotalsLinesAndKeysTheDedupeKeyByPeriod()
    {
        var payRun = new PayRunDto
        {
            PayPeriod = new PayPeriodDto
            {
                TaxYear = 2026, PeriodNumber = 3, PayFrequency = "monthly",
                PeriodEnd = new DateOnly(2026, 6, 30),
            },
            Lines = [new PayRunLineDto { EmployeeId = Guid.NewGuid(), GrossPay = 2_000m }],
        };
        var terms = new PensionContributionTerms(
            PensionContributionBasis.PensionablePay, PensionReliefMethod.NetPay, 0.05m, 0.03m);

        var schedule = PensionScheduleBuilder.Build(payRun, terms);

        Assert.Equal("pension.schedule:2026:3", schedule.DedupeKey);
        Assert.Equal(100m, schedule.TotalEmployee);
        Assert.Equal(60m, schedule.TotalEmployer);
    }
}
