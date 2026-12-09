// ---------------------------------------------------------------------------
// The contribution schedule for one pay period: one line per worker plus totals,
// built from a committed pay run. The DedupeKey is the natural key for the
// period, so however often it is submitted the hub's outbox holds one event and
// the provider receives one schedule.
// ---------------------------------------------------------------------------
using Hmrc.Rti.Api.Infrastructure;

namespace Hmrc.Rti.Api.Application.Pension;

public sealed record PensionScheduleLine(
    Guid EmployeeId, string EmployeeNumber, string EmployeeName, decimal PensionablePay,
    PensionContribution Contribution);

public sealed record PensionContributionSchedule(
    int TaxYear,
    int PeriodNumber,
    DateOnly PeriodEnd,
    DateOnly PaymentDate,
    string Basis,
    string ReliefMethod,
    IReadOnlyList<PensionScheduleLine> Lines,
    decimal TotalEmployee,
    decimal TotalEmployer,
    decimal TotalReliefClaimed)
{
    public string DedupeKey => $"pension.schedule:{TaxYear}:{PeriodNumber}";
}

public static class PensionScheduleBuilder
{
    public static PensionContributionSchedule Build(PayRunDto payRun, PensionContributionTerms terms)
    {
        var frequency = PensionRules.ParseFrequency(payRun.PayPeriod.PayFrequency)
                        ?? throw new ArgumentException(
                            $"Unrecognised pay frequency '{payRun.PayPeriod.PayFrequency}'.");
        var thresholds = PensionRules.ForDate(payRun.PayPeriod.PeriodEnd).ForPeriod(frequency);

        var lines = payRun.Lines
            .Select(l => new PensionScheduleLine(
                l.EmployeeId, l.EmployeeNumber, l.EmployeeName, l.GrossPay,
                PensionContributionCalculator.Calculate(l.GrossPay, terms, thresholds)))
            .Where(l => l.Contribution.Total > 0)
            .ToList();

        return new PensionContributionSchedule(
            payRun.PayPeriod.TaxYear, payRun.PayPeriod.PeriodNumber,
            payRun.PayPeriod.PeriodEnd, payRun.PayPeriod.PaymentDate,
            terms.Basis.ToString(), terms.Relief.ToString(), lines,
            lines.Sum(l => l.Contribution.EmployeeContribution),
            lines.Sum(l => l.Contribution.EmployerContribution),
            lines.Sum(l => l.Contribution.ReliefClaimedByProvider));
    }
}
