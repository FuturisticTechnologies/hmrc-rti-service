using System.Text.Json;
using Hmrc.Rti.Api.Application;
using Hmrc.Rti.Api.Application.Smp;
using Hmrc.Rti.Api.Domain;
using Hmrc.Rti.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Payroll.Platform;
using Xunit;

namespace Hmrc.Rti.Tests;

/// <summary>
/// The acceptance criterion: the SMP rate change falls on the correct week and
/// is visible as evidence on the pay run, and maternity pay that cannot be
/// supported blocks the filing. Plus the EPS recovery fields.
/// </summary>
public class SmpFpsEvidenceTests
{
    private const string Paye = "123/AB456";
    private const string AccountsOffice = "123PA00012345";

    private readonly DbContextOptions<RtiDbContext> _options =
        new DbContextOptionsBuilder<RtiDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    private readonly TenantContext _tenant =
        new() { TenantId = Guid.NewGuid(), UserId = Guid.NewGuid(), IsResolved = true };

    // SMP starts Sunday 1 June 2025, so week 7 starts 13 July - inside this period.
    private static SmpEmployeeRequest Employee(decimal awe = 300m) => new()
    {
        EmployeeNumber = "001",
        ExpectedDueDate = new DateOnly(2025, 8, 13),
        EmploymentStartDate = new DateOnly(2023, 1, 1),
        LeaveStartDate = new DateOnly(2025, 6, 1),
        AverageWeeklyEarnings = awe,
    };

    private PayRunDto PayRun() => new()
    {
        Id = Guid.NewGuid(),
        TenantId = _tenant.TenantId,
        Status = "committed",
        LedgerEntryHash = "abc123",
        EmployeeCount = 1,
        GrossEarnings = 3000.00m,
        TotalPayeTax = 500.00m,
        TotalEmployeeNi = 180.00m,
        TotalEmployerNi = 250.00m,
        PayPeriod = new PayPeriodDto
        {
            TaxYear = 2025,
            PeriodNumber = 4,
            PeriodStart = new DateOnly(2025, 7, 6),
            PeriodEnd = new DateOnly(2025, 8, 5),
            PaymentDate = new DateOnly(2025, 7, 31),
        },
        Lines =
        [
            new PayRunLineDto
            {
                EmployeeId = Guid.NewGuid(), EmployeeNumber = "001", EmployeeName = "A Worker",
                GrossPay = 3000.00m, PayeTax = 500.00m, TaxCode = "1257L",
                NiCategory = "A", EmployeeNi = 180.00m, EmployerNi = 250.00m,
            },
        ],
    };

    private SubmissionService Service(PayRunDto payRun) =>
        new(new RtiDbContext(_options, _tenant), new FixedPayrollApi(payRun), new NoHmrc(), _tenant,
            NullLogger<SubmissionService>.Instance);

    private static CreateFpsRequest Request(PayRunDto payRun, SmpEmployeeRequest employee) => new()
    {
        PayRunId = payRun.Id,
        EmployerPayeReference = Paye,
        AccountsOfficeReference = AccountsOffice,
        MaternityPay = [employee],
        // The fixed 2025 payment date is long past, so the FPS is late.
        LateReportingReason = "G",
    };

    [Fact]
    public async Task The_rate_change_is_in_the_fps_payload_on_week_seven()
    {
        var payRun = PayRun();
        var created = await Service(payRun).CreateFpsAsync(Request(payRun, Employee()), "token", default);

        Assert.Equal(nameof(RtiSubmissionStatus.Validated), created.Status);

        using var doc = JsonDocument.Parse(await Service(payRun).GetPayloadAsync(created.Id, default));
        var change = doc.RootElement.GetProperty("employees")[0]
            .GetProperty("statutoryMaternityPay").GetProperty("rateChange");

        Assert.Equal(7, change.GetProperty("weekNumber").GetInt32());
        Assert.Equal("2025-07-13", change.GetProperty("startDate").GetString());
        Assert.Equal("in_period", change.GetProperty("timing").GetString());
        Assert.Equal(187.18m, change.GetProperty("standardAmount").GetDecimal());
    }

    [Fact]
    public async Task An_ineligible_employee_blocks_the_filing_and_is_kept_as_failed()
    {
        var payRun = PayRun();

        var error = await Assert.ThrowsAsync<ApiException>(
            () => Service(payRun).CreateFpsAsync(Request(payRun, Employee(awe: 50m)), "token", default));

        Assert.Equal(422, error.StatusCode);
        Assert.Contains("lower earnings limit", error.Message);

        var stored = Assert.Single(await Service(payRun).ListAsync(null, null, null, default));
        Assert.Equal(nameof(RtiSubmissionStatus.Failed), stored.Status);
    }

    [Fact]
    public void An_fps_without_maternity_pay_carries_no_smp_evidence()
    {
        var json = RtiEnvelopeBuilder.BuildFps(PayRun(), Paye, AccountsOffice, "corr-1");

        Assert.DoesNotContain("statutoryMaternityPay", json);
    }

    [Fact]
    public void The_eps_reports_smp_recovery_beside_the_gross_liability()
    {
        var json = RtiEnvelopeBuilder.BuildEps(
            2025, 4, Paye, AccountsOffice, "corr-2",
            totalEmployeeNi: 300.00m, totalEmployerNi: 420.00m, totalPayeTax: 800.00m,
            noPaymentForPeriod: false, smpRecovered: 1000.00m, smpNicCompensation: 30.00m);

        using var doc = JsonDocument.Parse(json);
        var declaration = doc.RootElement.GetProperty("declaration");
        var recovery = declaration.GetProperty("statutoryPayRecovery");

        Assert.Equal(1000.00m, recovery.GetProperty("smpRecovered").GetDecimal());
        Assert.Equal(30.00m, recovery.GetProperty("nicCompensationOnSmp").GetDecimal());
        Assert.Equal(1030.00m, recovery.GetProperty("totalRecovered").GetDecimal());
        Assert.Equal(1520.00m, declaration.GetProperty("totalLiability").GetDecimal());
    }

    [Fact]
    public void Smp_compensation_cannot_exceed_the_smp_recovered()
    {
        var request = new CreateEpsRequest
        {
            TaxYear = 2025, PeriodNumber = 4, EmployerPayeReference = Paye, AccountsOfficeReference = AccountsOffice,
            SmpRecovered = 10.00m, SmpNicCompensation = 10.01m,
        };

        var error = Assert.Throws<ApiException>(
            () => RtiRequestValidator.EnsureValid(request, new DateOnly(2026, 9, 24)));

        Assert.Equal(400, error.StatusCode);
        Assert.Contains("smpNicCompensation", error.Errors!.Keys);
    }

    private sealed class FixedPayrollApi(PayRunDto payRun) : IPayrollApiClient
    {
        public Task<PayRunDto> GetPayRunAsync(
            Guid payRunId, string bearerToken, Guid tenantId, CancellationToken ct) =>
            Task.FromResult(payRun);
    }

    private sealed class NoHmrc : IHmrcClient
    {
        public Task<HmrcSubmissionResult> SubmitAsync(RtiSubmission submission, CancellationToken ct) =>
            throw new NotSupportedException("These tests build submissions; none is transmitted.");
    }
}
