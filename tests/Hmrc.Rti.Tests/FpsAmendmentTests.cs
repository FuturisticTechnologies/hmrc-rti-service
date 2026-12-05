using System.Text.Json;
using Hmrc.Rti.Api.Application;
using Xunit;

namespace Hmrc.Rti.Tests;

public class FpsAmendmentTests
{
    private static string Fps(string gross, string taxToDate) =>
        $$$"""{"totals":{"grossEarnings":"{{{gross}}}"},"employees":[{"payrollId":"001","pay":{"gross":"{{{gross}}}"},"paye":{"taxPaidToDate":"{{{taxToDate}}}"},"nationalInsurance":{}}]}""";

    [Fact]
    public void Diff_names_the_corrected_pay_run_and_worker_figures()
    {
        var changes = FpsAmendment.Diff(Fps("100.00", "10.00"), Fps("100.00", "12.00"));

        var change = Assert.Single(changes);
        Assert.Contains("worker 001 paye.taxPaidToDate", change);
    }

    [Fact]
    public void Diff_is_empty_when_nothing_changed() =>
        Assert.Empty(FpsAmendment.Diff(Fps("100.00", "10.00"), Fps("100.00", "10.00")));

    [Fact]
    public void Stamp_links_the_amendment_to_the_original()
    {
        var id = Guid.NewGuid();
        var stamped = JsonDocument.Parse(FpsAmendment.Stamp(Fps("1", "1"), id, "HMRC-1", "typo"));

        var block = stamped.RootElement.GetProperty("amendment");
        Assert.Equal(id, block.GetProperty("amendsSubmissionId").GetGuid());
        Assert.Equal("HMRC-1", block.GetProperty("amendsHmrcSubmissionId").GetString());
    }
}
