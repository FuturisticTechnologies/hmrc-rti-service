// ---------------------------------------------------------------------------
// SMP evidence for a pay run.
//
// The payroll API sends no maternity data, so the caller supplies it with the
// FPS request. Each entry is assessed for eligibility, scheduled, and reduced
// to the weeks that overlap the pay run's period. That slice goes into the FPS
// payload, so the week the rate changes from higher to standard is on the
// record for the pay run it occurs in.
//
// Anything that stops the pay run being filed (ineligible, no rates for the
// year, SMP not running in this period, employee not on the pay run) comes back
// as an error. Maternity pay is never dropped or guessed.
// ---------------------------------------------------------------------------
using Hmrc.Rti.Api.Infrastructure;

namespace Hmrc.Rti.Api.Application.Smp;

/// <summary>The maternity facts for one employee on a pay run.</summary>
public sealed record SmpEmployeeRequest
{
    /// <summary>Matches the pay run line's payroll id.</summary>
    public string EmployeeNumber { get; init; } = string.Empty;

    public DateOnly ExpectedDueDate { get; init; }
    public DateOnly EmploymentStartDate { get; init; }

    /// <summary>The SMP start date.</summary>
    public DateOnly LeaveStartDate { get; init; }

    public decimal AverageWeeklyEarnings { get; init; }

    /// <summary>Contractual pay per week, inclusive of SMP; entry 0 is week 1.</summary>
    public IReadOnlyList<decimal>? ContractualWeeklyPay { get; init; }
}

public sealed record SmpWeekEvidence(
    int WeekNumber,
    DateOnly StartDate,
    DateOnly EndDate,
    string Band,
    decimal StatutoryAmount,
    decimal TopUp,
    bool IsRateChange);

/// <param name="Timing">Where the change falls against the pay period: before_period, in_period or after_period.</param>
public sealed record SmpRateChangeEvidence(
    int WeekNumber,
    DateOnly StartDate,
    string Timing,
    decimal HigherAmount,
    decimal StandardAmount);

/// <param name="Weeks">The SMP weeks overlapping the pay period; empty if blocked.</param>
public sealed record SmpPayRunEvidence(
    string EmployeeNumber,
    bool Eligible,
    IReadOnlyList<string> Errors,
    IReadOnlyList<SmpWeekEvidence> Weeks,
    SmpRateChangeEvidence? RateChange);

public sealed record SmpAssessment(
    IReadOnlyDictionary<string, SmpPayRunEvidence> Evidence,
    IReadOnlyList<string> Errors)
{
    public static SmpAssessment None { get; } = new(new Dictionary<string, SmpPayRunEvidence>(), []);
}

public static class SmpPayRunAssessor
{
    public static SmpAssessment AssessAll(IReadOnlyList<SmpEmployeeRequest>? requests, PayRunDto payRun)
    {
        if (requests is null || requests.Count == 0)
        {
            return SmpAssessment.None;
        }

        var onPayRun = payRun.Lines.Select(l => l.EmployeeNumber).ToHashSet(StringComparer.Ordinal);
        var evidence = new Dictionary<string, SmpPayRunEvidence>(StringComparer.Ordinal);
        var errors = new List<string>();

        foreach (var request in requests)
        {
            var number = request.EmployeeNumber.Trim();

            if (!onPayRun.Contains(number))
            {
                errors.Add($"Maternity pay was supplied for employee {number}, who is not on this pay run.");
                continue;
            }

            var result = Assess(request with { EmployeeNumber = number }, payRun.PayPeriod);
            evidence[number] = result;
            errors.AddRange(result.Errors.Select(e => $"Maternity pay for employee {number}: {e}"));
        }

        return new SmpAssessment(evidence, errors);
    }

    public static SmpPayRunEvidence Assess(SmpEmployeeRequest request, PayPeriodDto period)
    {
        IReadOnlyList<SmpWeek> schedule;
        try
        {
            var eligibility = SmpEligibility.Evaluate(new SmpEligibilityInput
            {
                ExpectedDueDate = request.ExpectedDueDate,
                EmploymentStartDate = request.EmploymentStartDate,
                AverageWeeklyEarnings = request.AverageWeeklyEarnings,
            });

            if (!eligibility.IsEligible)
            {
                return Blocked(request, false, eligibility.Errors);
            }

            schedule = SmpCalculator.Calculate(new SmpCalculationInput
            {
                SmpStartDate = request.LeaveStartDate,
                AverageWeeklyEarnings = request.AverageWeeklyEarnings,
                ContractualWeeklyPay = request.ContractualWeeklyPay ?? [],
            });
        }
        catch (InvalidOperationException ex)
        {
            // No rates for a year involved: a configuration gap, reported as blocking.
            return Blocked(request, false, [ex.Message]);
        }

        var inPeriod = schedule
            .Where(w => w.EndDate >= period.PeriodStart && w.StartDate <= period.PeriodEnd)
            .ToList();

        if (inPeriod.Count == 0)
        {
            return Blocked(request, true,
                [$"SMP runs {schedule[0].StartDate:yyyy-MM-dd} to {schedule[^1].EndDate:yyyy-MM-dd}, " +
                 $"which does not overlap the pay period {period.PeriodStart:yyyy-MM-dd} to {period.PeriodEnd:yyyy-MM-dd}."]);
        }

        var change = schedule.Single(w => w.IsRateChange);
        var timing = change.StartDate < period.PeriodStart ? "before_period"
            : change.StartDate > period.PeriodEnd ? "after_period"
            : "in_period";

        return new SmpPayRunEvidence(
            request.EmployeeNumber,
            Eligible: true,
            Errors: [],
            Weeks: inPeriod.Select(w => new SmpWeekEvidence(
                w.WeekNumber, w.StartDate, w.EndDate, w.Band.ToString(),
                w.StatutoryAmount, w.TopUp, w.IsRateChange)).ToArray(),
            RateChange: new SmpRateChangeEvidence(
                change.WeekNumber, change.StartDate, timing,
                HigherAmount: schedule[change.WeekNumber - 2].StatutoryAmount,
                StandardAmount: change.StatutoryAmount));
    }

    private static SmpPayRunEvidence Blocked(
        SmpEmployeeRequest request, bool eligible, IReadOnlyList<string> errors) =>
        new(request.EmployeeNumber, eligible, errors, [], null);
}
