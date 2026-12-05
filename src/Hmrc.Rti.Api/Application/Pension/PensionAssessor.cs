// ---------------------------------------------------------------------------
// Assesses one worker against the auto-enrolment duties for one pay period.
//
// Not being eligible is a result, not an absence of one. Every worker is
// returned with a category, an action, the reason and the figures behind it, so
// a payroll operator can see why nothing was done instead of finding a gap.
// A worker whose data is incomplete is returned as CannotAssess for the same
// reason: silence would look identical to "assessed and fine".
//
// Pure: no I/O, no clock. The caller supplies the assessment date.
// ---------------------------------------------------------------------------
namespace Hmrc.Rti.Api.Application.Pension;

/// <summary>The worker's category under the auto-enrolment legislation.</summary>
public enum PensionWorkerCategory
{
    /// <summary>The worker could not be categorised because data is missing.</summary>
    NotAssessed = 0,

    /// <summary>Aged 22 to state pension age and earning above the earnings trigger.</summary>
    EligibleJobholder,

    /// <summary>A jobholder who is not eligible, who can opt in. Employer contributions are due.</summary>
    NonEligibleJobholder,

    /// <summary>Earning at or below the lower qualifying limit. Can ask to join; no contributions due.</summary>
    EntitledWorker,

    /// <summary>Under the minimum age or over the maximum age.</summary>
    NotInScope,
}

/// <summary>What the employer must do, or has already done, for the worker.</summary>
public enum PensionAction
{
    /// <summary>No duty arises this period.</summary>
    NoDuty = 0,

    /// <summary>Enrol the worker automatically.</summary>
    AutoEnrol,

    /// <summary>Enrol the worker again on the cyclical re-enrolment date.</summary>
    ReEnrol,

    /// <summary>An eligible jobholder whose enrolment is deferred by a postponement notice.</summary>
    Postponed,

    /// <summary>Join the worker because they opted in or asked to join.</summary>
    Join,

    /// <summary>The worker is already an active member. Nothing to do.</summary>
    AlreadyMember,

    /// <summary>The worker could not be assessed. Needs an operator.</summary>
    CannotAssess,
}

/// <summary>Why the action was reached.</summary>
public enum PensionReason
{
    EligibleNotYetEnrolled = 0,
    PostponementActive,
    PostponementEnded,
    ThresholdCrossed,
    CyclicalReenrolment,
    AlreadyMember,
    OptedOutAwaitingReenrolment,
    OptInRequested,
    OptInAvailable,
    BelowAutoEnrolmentThresholds,
    AgeOutOfRange,
    MissingWorkerData,
}

/// <summary>The worker's pension scheme membership.</summary>
public enum PensionMembership
{
    NotMember = 0,
    Member,
    OptedOut,

    /// <summary>The worker stopped active membership, other than by opting out.</summary>
    Ceased,
}

/// <summary>What is known about the worker before this assessment.</summary>
/// <param name="DateOfBirth">Required to assess.</param>
/// <param name="StatePensionAgeDate">The date the worker reaches state pension age. Required to assess.</param>
/// <param name="Membership">Current membership.</param>
/// <param name="LeftSchemeOn">When the worker opted out or ceased; used for cyclical re-enrolment.</param>
/// <param name="PostponedUntil">End of a postponement period for which notice was given, if any.</param>
/// <param name="JoinRequested">The worker has asked to join, or has opted in.</param>
/// <param name="PreviousCategory">The category recorded for the previous run, used to spot a threshold crossing.</param>
public sealed record PensionWorkerState
{
    public DateOnly? DateOfBirth { get; init; }
    public DateOnly? StatePensionAgeDate { get; init; }
    public PensionMembership Membership { get; init; } = PensionMembership.NotMember;
    public DateOnly? LeftSchemeOn { get; init; }
    public DateOnly? PostponedUntil { get; init; }
    public bool JoinRequested { get; init; }
    public PensionWorkerCategory? PreviousCategory { get; init; }
}

/// <summary>The pay period being assessed.</summary>
/// <param name="AssessmentDate">The date age is measured at, normally the end of the pay period.</param>
/// <param name="Frequency">How often the worker is paid.</param>
/// <param name="LastReenrolmentDate">
/// The employer's most recent cyclical re-enrolment date on or before the
/// assessment date. Null when none has fallen due yet.
/// </param>
public sealed record PensionAssessmentContext(
    DateOnly AssessmentDate,
    PensionPayFrequency Frequency,
    DateOnly? LastReenrolmentDate = null);

/// <summary>The outcome of assessing one worker for one pay period.</summary>
public sealed record PensionAssessment(
    PensionWorkerCategory Category,
    PensionAction Action,
    PensionReason Reason,
    string Detail,
    DateOnly AssessmentDate,
    int? Age,
    decimal Earnings,
    PeriodThresholds? Thresholds,
    PensionWorkerCategory? PreviousCategory,
    DateOnly? RulesEffectiveFrom)
{
    /// <summary>True when the worker crossed a threshold since the previous run.</summary>
    public bool CategoryChanged => PreviousCategory.HasValue && PreviousCategory.Value != Category;

    /// <summary>True when the employer must act: enrol, re-enrol or join the worker.</summary>
    public bool RequiresEnrolment => Action is PensionAction.AutoEnrol or PensionAction.ReEnrol or PensionAction.Join;
}

public static class PensionAssessor
{
    public static PensionAssessment Assess(
        PensionWorkerState worker, decimal earnings, PensionAssessmentContext context)
    {
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(context);

        var date = context.AssessmentDate;

        if (worker.DateOfBirth is not DateOnly dob || worker.StatePensionAgeDate is not DateOnly spa)
        {
            return new PensionAssessment(
                PensionWorkerCategory.NotAssessed,
                PensionAction.CannotAssess,
                PensionReason.MissingWorkerData,
                "Date of birth or state pension age date is missing, so age cannot be tested.",
                date, null, earnings, null, worker.PreviousCategory, null);
        }

        var rules = PensionRules.ForDate(date);
        var thresholds = rules.ForPeriod(context.Frequency);
        var age = AgeOn(dob, date);

        PensionAssessment Result(
            PensionWorkerCategory category, PensionAction action, PensionReason reason, string detail) =>
            new(category, action, reason, detail, date, age, earnings, thresholds,
                worker.PreviousCategory, rules.EffectiveFrom);

        if (age < rules.MinimumAge || age > rules.MaximumAge)
        {
            return Result(
                PensionWorkerCategory.NotInScope, PensionAction.NoDuty, PensionReason.AgeOutOfRange,
                $"Age {age} is outside {rules.MinimumAge} to {rules.MaximumAge}.");
        }

        var category = Categorise(earnings, age, date, spa, rules, thresholds);

        if (worker.Membership == PensionMembership.Member)
        {
            return Result(category, PensionAction.AlreadyMember, PensionReason.AlreadyMember,
                "The worker is already an active member of the scheme.");
        }

        switch (category)
        {
            case PensionWorkerCategory.NonEligibleJobholder:
                return worker.JoinRequested
                    ? Result(category, PensionAction.Join, PensionReason.OptInRequested,
                        "The worker opted in. The employer must join them and pay contributions.")
                    : Result(category, PensionAction.NoDuty, PensionReason.OptInAvailable,
                        "Not eligible for automatic enrolment; the worker may opt in.");

            case PensionWorkerCategory.EntitledWorker:
                return worker.JoinRequested
                    ? Result(category, PensionAction.Join, PensionReason.OptInRequested,
                        "The worker asked to join. The employer must join them; no contributions are required.")
                    : Result(category, PensionAction.NoDuty, PensionReason.BelowAutoEnrolmentThresholds,
                        $"Earnings of £{earnings:0.00} are at or below the lower qualifying limit of £{thresholds.QualifyingLower:0.00}.");

            default:
                return AssessEligible(worker, earnings, context, thresholds, Result);
        }
    }

    private static PensionAssessment AssessEligible(
        PensionWorkerState worker,
        decimal earnings,
        PensionAssessmentContext context,
        PeriodThresholds thresholds,
        Func<PensionWorkerCategory, PensionAction, PensionReason, string, PensionAssessment> result)
    {
        const PensionWorkerCategory Eligible = PensionWorkerCategory.EligibleJobholder;
        var date = context.AssessmentDate;
        var crossed = worker.PreviousCategory is PensionWorkerCategory previous && previous != Eligible
                      && previous != PensionWorkerCategory.NotAssessed;

        // A worker who has left the scheme is not enrolled again until the next
        // cyclical re-enrolment date, unless they have since dropped out of
        // eligibility and come back, which is a new crossing.
        if (worker.LeftSchemeOn is DateOnly left)
        {
            if (crossed)
            {
                return result(Eligible, PensionAction.AutoEnrol, PensionReason.ThresholdCrossed,
                    $"The worker became an eligible jobholder again (earnings £{earnings:0.00} above £{thresholds.EarningsTrigger:0.00}).");
            }

            if (context.LastReenrolmentDate is DateOnly reenrolment && left < reenrolment)
            {
                return result(Eligible, PensionAction.ReEnrol, PensionReason.CyclicalReenrolment,
                    $"The worker left the scheme on {left:yyyy-MM-dd}, before the re-enrolment date of {reenrolment:yyyy-MM-dd}.");
            }

            return result(Eligible, PensionAction.NoDuty, PensionReason.OptedOutAwaitingReenrolment,
                $"The worker left the scheme on {left:yyyy-MM-dd}; no re-enrolment date has passed since.");
        }

        if (worker.PostponedUntil is DateOnly until)
        {
            return date < until
                ? result(Eligible, PensionAction.Postponed, PensionReason.PostponementActive,
                    $"Enrolment is postponed until {until:yyyy-MM-dd}.")
                : result(Eligible, PensionAction.AutoEnrol, PensionReason.PostponementEnded,
                    $"Postponement ended on {until:yyyy-MM-dd} and the worker is still eligible.");
        }

        return crossed
            ? result(Eligible, PensionAction.AutoEnrol, PensionReason.ThresholdCrossed,
                $"The worker crossed into eligibility (earnings £{earnings:0.00} above £{thresholds.EarningsTrigger:0.00}).")
            : result(Eligible, PensionAction.AutoEnrol, PensionReason.EligibleNotYetEnrolled,
                $"Earnings of £{earnings:0.00} are above the trigger of £{thresholds.EarningsTrigger:0.00}.");
    }

    /// <summary>
    /// The thresholds are strict: earnings must exceed the trigger to be eligible
    /// and exceed the lower limit to be a jobholder. Earnings equal to a limit
    /// fall on the lower side.
    /// </summary>
    private static PensionWorkerCategory Categorise(
        decimal earnings, int age, DateOnly date, DateOnly statePensionAgeDate,
        PensionRules rules, PeriodThresholds thresholds)
    {
        if (earnings <= thresholds.QualifyingLower)
        {
            return PensionWorkerCategory.EntitledWorker;
        }

        var inEligibleAgeBand = age >= rules.AutoEnrolmentMinimumAge && date < statePensionAgeDate;

        return inEligibleAgeBand && earnings > thresholds.EarningsTrigger
            ? PensionWorkerCategory.EligibleJobholder
            : PensionWorkerCategory.NonEligibleJobholder;
    }

    internal static int AgeOn(DateOnly dateOfBirth, DateOnly on)
    {
        var age = on.Year - dateOfBirth.Year;
        if (on < dateOfBirth.AddYears(age))
        {
            age--;
        }

        return age;
    }
}
