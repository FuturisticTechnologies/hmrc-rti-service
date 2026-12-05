using Hmrc.Rti.Api.Application.Pension;
using Xunit;

namespace Hmrc.Rti.Tests;

public class PensionAssessorTests
{
    // Monthly thresholds 2026/27: trigger 833, qualifying lower 520.
    private static readonly DateOnly Date = new(2026, 6, 30);
    private static readonly PensionAssessmentContext Monthly = new(Date, PensionPayFrequency.Monthly);

    private static PensionWorkerState Worker(
        int age = 35,
        PensionMembership membership = PensionMembership.NotMember,
        DateOnly? leftSchemeOn = null,
        DateOnly? postponedUntil = null,
        bool joinRequested = false,
        PensionWorkerCategory? previous = null) =>
        new()
        {
            DateOfBirth = Date.AddYears(-age).AddDays(-30),
            StatePensionAgeDate = Date.AddYears(-age).AddDays(-30).AddYears(67),
            Membership = membership,
            LeftSchemeOn = leftSchemeOn,
            PostponedUntil = postponedUntil,
            JoinRequested = joinRequested,
            PreviousCategory = previous,
        };

    // --- Categorisation -----------------------------------------------------

    [Fact]
    public void AnAdultEarningAboveTheTriggerIsAnEligibleJobholderAndIsEnrolled()
    {
        var a = PensionAssessor.Assess(Worker(), 2_000m, Monthly);

        Assert.Equal(PensionWorkerCategory.EligibleJobholder, a.Category);
        Assert.Equal(PensionAction.AutoEnrol, a.Action);
        Assert.Equal(PensionReason.EligibleNotYetEnrolled, a.Reason);
        Assert.True(a.RequiresEnrolment);
        Assert.Equal(35, a.Age);
        Assert.Equal(833m, a.Thresholds!.EarningsTrigger);
    }

    [Fact]
    public void EarningsExactlyAtTheTriggerAreNotEligible()
    {
        var a = PensionAssessor.Assess(Worker(), 833m, Monthly);

        Assert.Equal(PensionWorkerCategory.NonEligibleJobholder, a.Category);
        Assert.Equal(PensionAction.NoDuty, a.Action);
    }

    [Fact]
    public void EarningsJustOverTheTriggerAreEligible()
    {
        var a = PensionAssessor.Assess(Worker(), 833.01m, Monthly);

        Assert.Equal(PensionWorkerCategory.EligibleJobholder, a.Category);
    }

    [Fact]
    public void EarningsBetweenTheLowerLimitAndTheTriggerMakeANonEligibleJobholder()
    {
        var a = PensionAssessor.Assess(Worker(), 600m, Monthly);

        Assert.Equal(PensionWorkerCategory.NonEligibleJobholder, a.Category);
        Assert.Equal(PensionAction.NoDuty, a.Action);
        Assert.Equal(PensionReason.OptInAvailable, a.Reason);
        Assert.False(a.RequiresEnrolment);
    }

    [Fact]
    public void EarningsExactlyAtTheLowerLimitMakeAnEntitledWorker()
    {
        var a = PensionAssessor.Assess(Worker(), 520m, Monthly);

        Assert.Equal(PensionWorkerCategory.EntitledWorker, a.Category);
        Assert.Equal(PensionAction.NoDuty, a.Action);
        Assert.Equal(PensionReason.BelowAutoEnrolmentThresholds, a.Reason);
    }

    [Fact]
    public void AWorkerUnder22EarningAboveTheTriggerIsNotEligible()
    {
        var a = PensionAssessor.Assess(Worker(age: 21), 2_000m, Monthly);

        Assert.Equal(PensionWorkerCategory.NonEligibleJobholder, a.Category);
        Assert.Equal(PensionAction.NoDuty, a.Action);
    }

    [Fact]
    public void AWorkerAtOrOverStatePensionAgeIsNotEligible()
    {
        var worker = Worker() with { StatePensionAgeDate = Date };

        var a = PensionAssessor.Assess(worker, 2_000m, Monthly);

        Assert.Equal(PensionWorkerCategory.NonEligibleJobholder, a.Category);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(75)]
    public void AWorkerOutsideTheAgeRangeIsNotInScopeButStillGetsAnOutcome(int age)
    {
        var worker = Worker(age: age) with { StatePensionAgeDate = Date.AddYears(-20) };

        var a = PensionAssessor.Assess(worker, 2_000m, Monthly);

        Assert.Equal(PensionWorkerCategory.NotInScope, a.Category);
        Assert.Equal(PensionAction.NoDuty, a.Action);
        Assert.Equal(PensionReason.AgeOutOfRange, a.Reason);
    }

    [Fact]
    public void Age22IsReachedOnTheBirthday()
    {
        var dob = new DateOnly(2004, 6, 30);
        var spa = dob.AddYears(68);

        var onBirthday = PensionAssessor.Assess(
            new PensionWorkerState { DateOfBirth = dob, StatePensionAgeDate = spa }, 2_000m, Monthly);
        var dayBefore = PensionAssessor.Assess(
            new PensionWorkerState { DateOfBirth = dob, StatePensionAgeDate = spa },
            2_000m, Monthly with { AssessmentDate = new DateOnly(2026, 6, 29) });

        Assert.Equal(PensionWorkerCategory.EligibleJobholder, onBirthday.Category);
        Assert.Equal(PensionWorkerCategory.NonEligibleJobholder, dayBefore.Category);
    }

    [Fact]
    public void ThresholdsFollowThePayFrequency()
    {
        // £500 a week is above the weekly trigger of £192 but £500 a month is not above £833.
        var weekly = PensionAssessor.Assess(Worker(), 500m, Monthly with { Frequency = PensionPayFrequency.Weekly });
        var monthly = PensionAssessor.Assess(Worker(), 500m, Monthly);

        Assert.Equal(PensionWorkerCategory.EligibleJobholder, weekly.Category);
        Assert.Equal(PensionWorkerCategory.EntitledWorker, monthly.Category);
    }

    // --- Missing data ---------------------------------------------------------

    [Fact]
    public void AWorkerWithNoDateOfBirthIsRecordedAsCannotAssessNotSkipped()
    {
        var a = PensionAssessor.Assess(new PensionWorkerState(), 2_000m, Monthly);

        Assert.Equal(PensionWorkerCategory.NotAssessed, a.Category);
        Assert.Equal(PensionAction.CannotAssess, a.Action);
        Assert.Equal(PensionReason.MissingWorkerData, a.Reason);
        Assert.Null(a.Age);
    }

    // --- Re-assessment on crossing a threshold ----------------------------------

    [Fact]
    public void CrossingUpIntoEligibilityIsFlaggedAndEnrols()
    {
        var a = PensionAssessor.Assess(Worker(previous: PensionWorkerCategory.EntitledWorker), 2_000m, Monthly);

        Assert.Equal(PensionWorkerCategory.EligibleJobholder, a.Category);
        Assert.Equal(PensionAction.AutoEnrol, a.Action);
        Assert.Equal(PensionReason.ThresholdCrossed, a.Reason);
        Assert.True(a.CategoryChanged);
    }

    [Fact]
    public void ACategoryThatHasNotChangedIsNotFlagged()
    {
        var a = PensionAssessor.Assess(Worker(previous: PensionWorkerCategory.EligibleJobholder), 2_000m, Monthly);

        Assert.False(a.CategoryChanged);
        Assert.Equal(PensionReason.EligibleNotYetEnrolled, a.Reason);
    }

    [Fact]
    public void CrossingDownOutOfEligibilityIsFlagged()
    {
        var a = PensionAssessor.Assess(Worker(previous: PensionWorkerCategory.EligibleJobholder), 300m, Monthly);

        Assert.Equal(PensionWorkerCategory.EntitledWorker, a.Category);
        Assert.True(a.CategoryChanged);
    }

    [Fact]
    public void ARunWithNoPreviousCategoryIsNotACrossing()
    {
        Assert.False(PensionAssessor.Assess(Worker(), 2_000m, Monthly).CategoryChanged);
    }

    // --- Membership -------------------------------------------------------------

    [Fact]
    public void AnActiveMemberNeedsNoAction()
    {
        var a = PensionAssessor.Assess(Worker(membership: PensionMembership.Member), 2_000m, Monthly);

        Assert.Equal(PensionWorkerCategory.EligibleJobholder, a.Category);
        Assert.Equal(PensionAction.AlreadyMember, a.Action);
        Assert.False(a.RequiresEnrolment);
    }

    // --- Postponement -------------------------------------------------------------

    [Fact]
    public void AnEligibleJobholderIsNotEnrolledDuringPostponement()
    {
        var a = PensionAssessor.Assess(
            Worker(postponedUntil: new DateOnly(2026, 7, 31)), 2_000m, Monthly);

        Assert.Equal(PensionAction.Postponed, a.Action);
        Assert.Equal(PensionReason.PostponementActive, a.Reason);
        Assert.False(a.RequiresEnrolment);
    }

    [Fact]
    public void AtTheEndOfPostponementAStillEligibleWorkerIsEnrolled()
    {
        var a = PensionAssessor.Assess(
            Worker(postponedUntil: Date), 2_000m, Monthly);

        Assert.Equal(PensionAction.AutoEnrol, a.Action);
        Assert.Equal(PensionReason.PostponementEnded, a.Reason);
    }

    [Fact]
    public void AtTheEndOfPostponementAWorkerWhoIsNoLongerEligibleIsNotEnrolled()
    {
        var a = PensionAssessor.Assess(
            Worker(postponedUntil: Date), 600m, Monthly);

        Assert.Equal(PensionAction.NoDuty, a.Action);
        Assert.Equal(PensionWorkerCategory.NonEligibleJobholder, a.Category);
    }

    // --- Opt-in -------------------------------------------------------------------

    [Fact]
    public void ANonEligibleJobholderWhoOptsInIsJoined()
    {
        var a = PensionAssessor.Assess(Worker(joinRequested: true), 600m, Monthly);

        Assert.Equal(PensionAction.Join, a.Action);
        Assert.Equal(PensionReason.OptInRequested, a.Reason);
        Assert.True(a.RequiresEnrolment);
    }

    [Fact]
    public void AnEntitledWorkerWhoAsksToJoinIsJoined()
    {
        var a = PensionAssessor.Assess(Worker(joinRequested: true), 300m, Monthly);

        Assert.Equal(PensionWorkerCategory.EntitledWorker, a.Category);
        Assert.Equal(PensionAction.Join, a.Action);
    }

    // --- Opt-out and cyclical re-enrolment ------------------------------------------

    [Fact]
    public void AnEligibleWorkerWhoOptedOutIsNotEnrolledAgainBeforeTheReenrolmentDate()
    {
        var worker = Worker(membership: PensionMembership.OptedOut, leftSchemeOn: new DateOnly(2026, 2, 1));

        var a = PensionAssessor.Assess(worker, 2_000m, Monthly);

        Assert.Equal(PensionAction.NoDuty, a.Action);
        Assert.Equal(PensionReason.OptedOutAwaitingReenrolment, a.Reason);
    }

    [Fact]
    public void AnEligibleWorkerWhoOptedOutBeforeTheReenrolmentDateIsReEnrolled()
    {
        var worker = Worker(membership: PensionMembership.OptedOut, leftSchemeOn: new DateOnly(2026, 2, 1));
        var context = Monthly with { LastReenrolmentDate = new DateOnly(2026, 6, 1) };

        var a = PensionAssessor.Assess(worker, 2_000m, context);

        Assert.Equal(PensionAction.ReEnrol, a.Action);
        Assert.Equal(PensionReason.CyclicalReenrolment, a.Reason);
        Assert.True(a.RequiresEnrolment);
    }

    [Fact]
    public void AWorkerWhoOptedOutAfterTheReenrolmentDateIsLeftAloneUntilTheNextCycle()
    {
        var worker = Worker(membership: PensionMembership.OptedOut, leftSchemeOn: new DateOnly(2026, 6, 10));
        var context = Monthly with { LastReenrolmentDate = new DateOnly(2026, 6, 1) };

        var a = PensionAssessor.Assess(worker, 2_000m, context);

        Assert.Equal(PensionAction.NoDuty, a.Action);
    }

    [Fact]
    public void ANonEligibleWorkerWhoOptedOutIsNotReEnrolledOnTheCycle()
    {
        var worker = Worker(membership: PensionMembership.OptedOut, leftSchemeOn: new DateOnly(2026, 2, 1));
        var context = Monthly with { LastReenrolmentDate = new DateOnly(2026, 6, 1) };

        var a = PensionAssessor.Assess(worker, 600m, context);

        Assert.Equal(PensionAction.NoDuty, a.Action);
    }

    [Fact]
    public void AWorkerWhoOptedOutAndLaterBecomesEligibleAgainIsEnrolledWithoutWaitingForTheCycle()
    {
        var worker = Worker(
            membership: PensionMembership.OptedOut,
            leftSchemeOn: new DateOnly(2026, 2, 1),
            previous: PensionWorkerCategory.NonEligibleJobholder);

        var a = PensionAssessor.Assess(worker, 2_000m, Monthly);

        Assert.Equal(PensionAction.AutoEnrol, a.Action);
        Assert.Equal(PensionReason.ThresholdCrossed, a.Reason);
    }

    // --- Rules by date ------------------------------------------------------------

    [Fact]
    public void TheAssessmentRecordsWhichRulesWereApplied()
    {
        var a = PensionAssessor.Assess(Worker(), 2_000m, Monthly);

        Assert.Equal(new DateOnly(2026, 4, 6), a.RulesEffectiveFrom);
        Assert.Equal(Date, a.AssessmentDate);
    }
}
