// ---------------------------------------------------------------------------
// Statutory Maternity Pay schedule: 39 weeks in two rate bands.
//
// Weeks 1-6 pay 90% of average weekly earnings (the higher rate); weeks 7-39
// pay the LOWER of the standard weekly rate and 90%. Week 7 is flagged as the
// rate change, so where pay drops is evidence rather than something to infer
// from the amounts. SMP weeks run in 7-day blocks from the SMP start date, and
// the standard rate is looked up per week so a leave spanning April picks up
// the new rate from the week it takes effect.
//
// Contractual maternity pay is inclusive of SMP and never leaves the employee
// with less: per week they receive max(SMP, contractual), and the excess is a
// top-up the employer funds alone. Eligibility is assessed separately.
// ---------------------------------------------------------------------------
namespace Hmrc.Rti.Api.Application.Smp;

public enum SmpRateBand
{
    Higher = 1,
    Standard = 2,
}

public sealed record SmpCalculationInput
{
    public DateOnly SmpStartDate { get; init; }
    public decimal AverageWeeklyEarnings { get; init; }

    /// <summary>Total contractual pay per week, inclusive of SMP; entry 0 is week 1.</summary>
    public IReadOnlyList<decimal> ContractualWeeklyPay { get; init; } = [];
}

/// <param name="IsRateChange">True on the first week of the standard band.</param>
public sealed record SmpWeek(
    int WeekNumber,
    DateOnly StartDate,
    DateOnly EndDate,
    SmpRateBand Band,
    decimal StatutoryAmount,
    decimal TopUp,
    bool IsRateChange)
{
    public decimal TotalPay => StatutoryAmount + TopUp;
}

public static class SmpCalculator
{
    /// <exception cref="InvalidOperationException">No standard rate for a week's date.</exception>
    public static IReadOnlyList<SmpWeek> Calculate(SmpCalculationInput input)
    {
        var higherRate = Money(input.AverageWeeklyEarnings * SmpRates.HigherRateFraction);
        var weeks = new List<SmpWeek>(SmpRates.MaxPaidWeeks);

        for (var number = 1; number <= SmpRates.MaxPaidWeeks; number++)
        {
            var start = input.SmpStartDate.AddDays((number - 1) * 7);
            var higher = number <= SmpRates.HigherRateWeeks;

            var statutory = higher
                ? higherRate
                : Math.Min(SmpRates.StandardRateOn(start), higherRate);

            var contractual = number <= input.ContractualWeeklyPay.Count
                ? Money(input.ContractualWeeklyPay[number - 1])
                : 0m;

            weeks.Add(new SmpWeek(
                number,
                start,
                start.AddDays(6),
                higher ? SmpRateBand.Higher : SmpRateBand.Standard,
                statutory,
                Math.Max(0m, contractual - statutory),
                IsRateChange: number == SmpRates.HigherRateWeeks + 1));
        }

        return weeks;
    }

    private static decimal Money(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
