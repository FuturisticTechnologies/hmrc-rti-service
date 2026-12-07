// ---------------------------------------------------------------------------
// Calculates a period's pension contribution schedule from a committed pay run
// and hands it to the integration hub's outbox for delivery to the scheme
// provider. The period is the dedupe key, so re-submitting never creates a
// second delivery.
// ---------------------------------------------------------------------------
using Hmrc.Rti.Api.Application.Pension;
using Hmrc.Rti.Api.Infrastructure;
using Payroll.Platform;

namespace Hmrc.Rti.Api.Application;

public sealed record SendPensionScheduleRequest
{
    public Guid PayRunId { get; init; }

    /// <summary>The hub's pension provider connection.</summary>
    public Guid ConnectionId { get; init; }

    public string Basis { get; init; } = nameof(PensionContributionBasis.QualifyingEarnings);
    public string Relief { get; init; } = nameof(PensionReliefMethod.NetPay);
    public decimal EmployeeRate { get; init; }
    public decimal EmployerRate { get; init; }
    public decimal? BandLower { get; init; }
    public decimal? BandUpper { get; init; }
}

public sealed record PensionScheduleResponse(PensionContributionSchedule Schedule, HubEventDto Delivery);

public sealed class PensionContributionService(
    IPayrollApiClient payroll, IIntegrationHubClient hub, TenantContext tenant)
{
    public const string EventType = "pension.contribution_schedule";

    public async Task<PensionScheduleResponse> SendAsync(
        SendPensionScheduleRequest request, string bearerToken, CancellationToken ct)
    {
        if (!Enum.TryParse<PensionContributionBasis>(request.Basis, true, out var basis)
            || !Enum.TryParse<PensionReliefMethod>(request.Relief, true, out var relief))
        {
            throw ApiException.BadRequest(
                "Unknown basis or relief method. Basis: " + string.Join(", ", Enum.GetNames<PensionContributionBasis>()) +
                ". Relief: " + string.Join(", ", Enum.GetNames<PensionReliefMethod>()));
        }

        var payRun = await payroll.GetPayRunAsync(request.PayRunId, bearerToken, tenant.TenantId, ct);

        PensionContributionSchedule schedule;
        try
        {
            schedule = PensionScheduleBuilder.Build(payRun, new PensionContributionTerms(
                basis, relief, request.EmployeeRate, request.EmployerRate, request.BandLower, request.BandUpper));
        }
        catch (ArgumentException ex)
        {
            throw ApiException.BadRequest(ex.Message);
        }

        var delivery = await hub.EnqueueAsync(
            request.ConnectionId, EventType, schedule.DedupeKey, schedule, bearerToken, tenant.TenantId, ct);

        return new PensionScheduleResponse(schedule, delivery);
    }
}
