// ---------------------------------------------------------------------------
// Pension auto-enrolment thresholds, versioned by the date they take effect.
//
// The earnings trigger, the qualifying earnings band and the age limits are
// reviewed every tax year, so they are held as data here and selected by the
// assessment date, never scattered through the assessment logic. A new tax year
// is one new entry in All.
//
// VERIFY every figure against gov.uk / The Pensions Regulator before release:
// they were entered from the published annual figures, not derived.
// ---------------------------------------------------------------------------
namespace Hmrc.Rti.Api.Application.Pension;

/// <summary>How often a worker is paid. Annual thresholds are scaled to this.</summary>
public enum PensionPayFrequency
{
    Weekly = 52,
    TwoWeekly = 26,
    FourWeekly = 13,
    Monthly = 12,
    Quarterly = 4,
    Annually = 1,
}

/// <summary>The earnings thresholds for one pay period, in pounds.</summary>
/// <param name="EarningsTrigger">Earnings above this make a worker of eligible age an eligible jobholder.</param>
/// <param name="QualifyingLower">Earnings above this make a worker a jobholder; at or below it, an entitled worker.</param>
/// <param name="QualifyingUpper">Top of the qualifying earnings band.</param>
public sealed record PeriodThresholds(decimal EarningsTrigger, decimal QualifyingLower, decimal QualifyingUpper);

/// <summary>One set of auto-enrolment thresholds, applying from <see cref="EffectiveFrom"/>.</summary>
/// <param name="EffectiveFrom">First date the thresholds apply to.</param>
/// <param name="AnnualEarningsTrigger">Annual earnings trigger for automatic enrolment.</param>
/// <param name="AnnualQualifyingLower">Lower limit of the qualifying earnings band.</param>
/// <param name="AnnualQualifyingUpper">Upper limit of the qualifying earnings band.</param>
/// <param name="MinimumAge">Youngest age at which a worker is a jobholder or entitled worker.</param>
/// <param name="AutoEnrolmentMinimumAge">Youngest age for an eligible jobholder.</param>
/// <param name="MaximumAge">Oldest age at which a worker is a jobholder or entitled worker.</param>
public sealed record PensionRules(
    DateOnly EffectiveFrom,
    decimal AnnualEarningsTrigger,
    decimal AnnualQualifyingLower,
    decimal AnnualQualifyingUpper,
    int MinimumAge = 16,
    int AutoEnrolmentMinimumAge = 22,
    int MaximumAge = 74)
{
    /// <summary>Every known set of thresholds, oldest first.</summary>
    public static IReadOnlyList<PensionRules> All { get; } =
    [
        // 2025/26.
        new PensionRules(
            EffectiveFrom: new DateOnly(2025, 4, 6),
            AnnualEarningsTrigger: 10_000m,
            AnnualQualifyingLower: 6_240m,
            AnnualQualifyingUpper: 50_270m),

        // 2026/27: figures held unchanged. VERIFY.
        new PensionRules(
            EffectiveFrom: new DateOnly(2026, 4, 6),
            AnnualEarningsTrigger: 10_000m,
            AnnualQualifyingLower: 6_240m,
            AnnualQualifyingUpper: 50_270m),
    ];

    /// <summary>
    /// The thresholds for an assessment made on <paramref name="assessmentDate"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The date is before the earliest thresholds held. Guessing at older figures
    /// would produce a plausible but wrong outcome, so this fails instead.
    /// </exception>
    public static PensionRules ForDate(DateOnly assessmentDate)
    {
        PensionRules? match = null;
        foreach (var rules in All)
        {
            if (rules.EffectiveFrom <= assessmentDate)
            {
                match = rules;
            }
        }

        return match ?? throw new ArgumentOutOfRangeException(
            nameof(assessmentDate),
            assessmentDate,
            $"No pension thresholds are held for dates before {All[0].EffectiveFrom:yyyy-MM-dd}.");
    }

    /// <summary>
    /// The annual thresholds scaled to one pay period, rounded to the nearest
    /// whole pound as the regulator's published per-period tables are
    /// (for example £833 a month and £192 a week for a £10,000 trigger).
    /// </summary>
    public PeriodThresholds ForPeriod(PensionPayFrequency frequency)
    {
        var periods = (int)frequency;
        return new PeriodThresholds(
            Scale(AnnualEarningsTrigger, periods),
            Scale(AnnualQualifyingLower, periods),
            Scale(AnnualQualifyingUpper, periods));
    }

    private static decimal Scale(decimal annual, int periods) =>
        Math.Round(annual / periods, 0, MidpointRounding.AwayFromZero);

    /// <summary>Maps the payroll API's pay frequency string. Null when it is not recognised.</summary>
    public static PensionPayFrequency? ParseFrequency(string? value) =>
        value?.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_') switch
        {
            "weekly" => PensionPayFrequency.Weekly,
            "fortnightly" or "two_weekly" or "biweekly" => PensionPayFrequency.TwoWeekly,
            "four_weekly" or "4_weekly" => PensionPayFrequency.FourWeekly,
            "monthly" => PensionPayFrequency.Monthly,
            "quarterly" => PensionPayFrequency.Quarterly,
            "annually" or "annual" or "yearly" => PensionPayFrequency.Annually,
            _ => null,
        };
}
