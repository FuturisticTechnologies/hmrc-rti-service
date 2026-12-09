using Hmrc.Rti.Api.Application.Pension;
using Xunit;

namespace Hmrc.Rti.Tests;

public class PensionContributionCalculatorTests
{
    private static readonly PeriodThresholds Monthly =
        PensionRules.ForDate(new DateOnly(2026, 6, 1)).ForPeriod(PensionPayFrequency.Monthly);

    [Fact]
    public void QualifyingEarningsNetPayReducesTaxablePay()
    {
        var terms = new PensionContributionTerms(
            PensionContributionBasis.QualifyingEarnings, PensionReliefMethod.NetPay, 0.05m, 0.03m);

        var c = PensionContributionCalculator.Calculate(2_520m, terms, Monthly);

        Assert.Equal(2_000m, c.ContributionBase); // 2520 - 520
        Assert.Equal(100m, c.EmployeeContribution);
        Assert.Equal(60m, c.EmployerContribution);
        Assert.Equal(100m, c.TaxablePayReduction);
    }

    [Fact]
    public void ReliefAtSourceLeavesTaxablePayAndClaimsBasicRate()
    {
        var terms = new PensionContributionTerms(
            PensionContributionBasis.PensionablePay, PensionReliefMethod.ReliefAtSource, 0.05m, 0.03m);

        var c = PensionContributionCalculator.Calculate(2_000m, terms, Monthly);

        Assert.Equal(100m, c.EmployeeContribution);
        Assert.Equal(80m, c.EmployeeDeduction);
        Assert.Equal(20m, c.ReliefClaimedByProvider);
        Assert.Equal(0m, c.TaxablePayReduction);
    }
}
