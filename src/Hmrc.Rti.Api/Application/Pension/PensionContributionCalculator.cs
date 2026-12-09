// ---------------------------------------------------------------------------
// Employer and employee pension contributions for one worker and pay period.
//
// The contribution base (qualifying earnings, a scheme-defined band, or total
// pensionable pay) and the tax relief method decide the figures. The relief
// method also decides the PAYE interaction, so it is returned with the amounts:
//
//  - Net pay arrangement: the employee contribution is taken before tax, so
//    taxable pay falls by the contribution.
//  - Relief at source: the employee pays the contribution net of basic rate tax,
//    taxable pay is unchanged, and the provider claims the basic rate relief.
//
// Employer contributions never change the worker's taxable pay.
//
// Pure: no I/O, no clock.
// ---------------------------------------------------------------------------
namespace Hmrc.Rti.Api.Application.Pension;

/// <summary>What the percentage contribution is applied to.</summary>
public enum PensionContributionBasis
{
    /// <summary>Earnings between the qualifying lower and upper limits, less the lower limit.</summary>
    QualifyingEarnings = 0,

    /// <summary>All earnings inside a scheme-defined band, less the band's lower edge.</summary>
    Banded,

    /// <summary>The worker's total pensionable pay.</summary>
    PensionablePay,
}

/// <summary>How the employee's tax relief is given.</summary>
public enum PensionReliefMethod
{
    NetPay = 0,
    ReliefAtSource,
}

public sealed record PensionContributionTerms(
    PensionContributionBasis Basis,
    PensionReliefMethod Relief,
    decimal EmployeeRate,
    decimal EmployerRate,
    decimal? BandLower = null,
    decimal? BandUpper = null,
    decimal BasicRate = 0.20m);

/// <param name="ContributionBase">The earnings the rates were applied to.</param>
/// <param name="EmployeeContribution">Gross employee contribution paid into the scheme.</param>
/// <param name="EmployerContribution">Employer contribution paid into the scheme.</param>
/// <param name="EmployeeDeduction">What is deducted from the worker's pay.</param>
/// <param name="ReliefClaimedByProvider">Basic rate relief the provider claims (relief at source only).</param>
/// <param name="TaxablePayReduction">How much taxable pay falls for PAYE (net pay only).</param>
public sealed record PensionContribution(
    decimal ContributionBase,
    decimal EmployeeContribution,
    decimal EmployerContribution,
    decimal EmployeeDeduction,
    decimal ReliefClaimedByProvider,
    decimal TaxablePayReduction)
{
    public decimal Total => EmployeeContribution + EmployerContribution;
}

public static class PensionContributionCalculator
{
    public static PensionContribution Calculate(
        decimal pensionablePay, PensionContributionTerms terms, PeriodThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(thresholds);

        if (terms.EmployeeRate < 0 || terms.EmployerRate < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(terms), "Contribution rates cannot be negative.");
        }

        var pay = Math.Max(pensionablePay, 0m);
        var contributionBase = terms.Basis switch
        {
            PensionContributionBasis.QualifyingEarnings =>
                Band(pay, thresholds.QualifyingLower, thresholds.QualifyingUpper),
            PensionContributionBasis.Banded =>
                Band(pay,
                    terms.BandLower ?? throw new ArgumentException("A banded basis needs BandLower.", nameof(terms)),
                    terms.BandUpper ?? throw new ArgumentException("A banded basis needs BandUpper.", nameof(terms))),
            _ => pay,
        };

        var employee = Round(contributionBase * terms.EmployeeRate);
        var employer = Round(contributionBase * terms.EmployerRate);

        return terms.Relief == PensionReliefMethod.ReliefAtSource
            ? new PensionContribution(contributionBase, employee, employer,
                EmployeeDeduction: Round(employee * (1 - terms.BasicRate)),
                ReliefClaimedByProvider: Round(employee * terms.BasicRate),
                TaxablePayReduction: 0m)
            : new PensionContribution(contributionBase, employee, employer,
                EmployeeDeduction: employee,
                ReliefClaimedByProvider: 0m,
                TaxablePayReduction: employee);
    }

    private static decimal Band(decimal pay, decimal lower, decimal upper) =>
        Math.Max(Math.Min(pay, upper) - lower, 0m);

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
