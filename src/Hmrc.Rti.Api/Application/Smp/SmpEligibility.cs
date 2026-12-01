// ---------------------------------------------------------------------------
// Statutory Maternity Pay eligibility: the two tests the ticket names.
//
//   - 26 weeks' continuous employment ending with the qualifying week, which
//     is the 15th week before the expected week of childbirth (EWC);
//   - average weekly earnings at or above the lower earnings limit in force in
//     the qualifying week.
//
// Weeks run Sunday to Saturday. Average weekly earnings is supplied by the
// payroll service, which owns the pay history. Notice, MATB1 and the other
// conditions are not assessed here.
// ---------------------------------------------------------------------------
namespace Hmrc.Rti.Api.Application.Smp;

public sealed record SmpEligibilityInput
{
    /// <summary>Any day; the EWC is the Sunday-Saturday week containing it.</summary>
    public DateOnly ExpectedDueDate { get; init; }

    public DateOnly EmploymentStartDate { get; init; }
    public decimal AverageWeeklyEarnings { get; init; }
}

/// <param name="QualifyingWeekStart">First day (Sunday) of the qualifying week.</param>
/// <param name="Errors">Why the employee does not qualify; empty when eligible.</param>
public sealed record SmpEligibilityOutcome(
    DateOnly QualifyingWeekStart,
    decimal LowerEarningsLimit,
    IReadOnlyList<string> Errors)
{
    public bool IsEligible => Errors.Count == 0;
}

public static class SmpEligibility
{
    private const int QualifyingWeeksBeforeEwc = 15;
    private const int ContinuousEmploymentWeeks = 26;

    public static DateOnly WeekStart(DateOnly date) => date.AddDays(-(int)date.DayOfWeek);

    /// <exception cref="InvalidOperationException">
    /// No rates for the qualifying week's tax year: a configuration gap, not an
    /// ineligible employee.
    /// </exception>
    public static SmpEligibilityOutcome Evaluate(SmpEligibilityInput input)
    {
        var qualifyingWeekStart = WeekStart(input.ExpectedDueDate).AddDays(-QualifyingWeeksBeforeEwc * 7);
        var rates = SmpRates.ForDate(qualifyingWeekStart);
        var errors = new List<string>();

        // The qualifying week plus the 25 before it make 26 weeks.
        var latestStart = qualifyingWeekStart.AddDays(-(ContinuousEmploymentWeeks - 1) * 7);
        if (input.EmploymentStartDate > latestStart)
        {
            errors.Add(
                $"Employment started {input.EmploymentStartDate:yyyy-MM-dd}; it must start on or before " +
                $"{latestStart:yyyy-MM-dd} to give {ContinuousEmploymentWeeks} weeks' continuous employment " +
                $"into the qualifying week beginning {qualifyingWeekStart:yyyy-MM-dd}.");
        }

        if (input.AverageWeeklyEarnings < rates.LowerEarningsLimit)
        {
            errors.Add(
                $"Average weekly earnings {input.AverageWeeklyEarnings:0.00} are below the lower earnings " +
                $"limit of {rates.LowerEarningsLimit:0.00}.");
        }

        return new SmpEligibilityOutcome(qualifyingWeekStart, rates.LowerEarningsLimit, errors);
    }
}
