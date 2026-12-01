// ---------------------------------------------------------------------------
// Statutory Maternity Pay rates, by tax year.
//
// Rates are data, not logic: HMRC changes them every April, so they live in one
// table. A tax year that is not in the table raises instead of falling back to
// the nearest year -- paying last year's rate because nobody added a row is
// worse than a loud failure.
//
// TODO(SNOV-141): add 2026-27 once the figures are confirmed against the
// gov.uk "Statutory pay rates" page. Deliberately not guessed.
// ---------------------------------------------------------------------------
namespace Hmrc.Rti.Api.Application.Smp;

/// <param name="TaxYear">Starting year, e.g. 2025 for 2025-26.</param>
/// <param name="StandardWeeklyRate">Flat weekly rate paid after the higher-rate weeks.</param>
/// <param name="LowerEarningsLimit">Average weekly earnings an employee must reach to qualify.</param>
/// <param name="StandardRateEffectiveFrom">
/// First day the standard rate applies: the first Sunday on or after 6 April,
/// which is not always 6 April itself.
/// </param>
public sealed record SmpRateSet(
    int TaxYear,
    decimal StandardWeeklyRate,
    decimal LowerEarningsLimit,
    DateOnly StandardRateEffectiveFrom);

public static class SmpRates
{
    /// <summary>Weeks paid at the higher rate (90% of average weekly earnings).</summary>
    public const int HigherRateWeeks = 6;

    /// <summary>Total weeks SMP is payable for.</summary>
    public const int MaxPaidWeeks = 39;

    public const decimal HigherRateFraction = 0.90m;

    private static readonly Dictionary<int, SmpRateSet> Table = new SmpRateSet[]
    {
        new(2024, 184.03m, 123m, new DateOnly(2024, 4, 7)),
        new(2025, 187.18m, 125m, new DateOnly(2025, 4, 6)),
    }.ToDictionary(r => r.TaxYear);

    /// <exception cref="InvalidOperationException">No rates are configured for the year.</exception>
    public static SmpRateSet ForTaxYear(int taxYear) =>
        Table.TryGetValue(taxYear, out var rates)
            ? rates
            : throw new InvalidOperationException(
                $"No SMP rates are configured for tax year {RtiEnvelopeBuilder.FormatTaxYear(taxYear)}.");

    public static SmpRateSet ForDate(DateOnly date) =>
        ForTaxYear(RtiRequestValidator.TaxYearOf(date));

    /// <summary>
    /// The standard weekly rate on a date. Before a year's rate takes effect the
    /// previous year's still applies; if that is not configured this raises.
    /// </summary>
    public static decimal StandardRateOn(DateOnly date)
    {
        var rates = ForDate(date);
        return date < rates.StandardRateEffectiveFrom
            ? ForTaxYear(rates.TaxYear - 1).StandardWeeklyRate
            : rates.StandardWeeklyRate;
    }
}
