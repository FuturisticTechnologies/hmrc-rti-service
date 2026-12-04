using System.Net;
using System.Text;
using Hmrc.Rti.Api.Domain;
using Hmrc.Rti.Api.Infrastructure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Payroll.Platform;
using Xunit;

namespace Hmrc.Rti.Tests;

/// <summary>
/// What the two outbound clients tell their caller when the other side fails.
/// Both go through the shared <see cref="ErrorMapper"/>, so a FastAPI 422 with a
/// "detail" array arrives as field messages and a 5xx never leaks upstream text.
/// </summary>
public class ClientErrorMappingTests
{
    private static readonly Guid PayRunId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    // --- payroll API client ---------------------------------------------------

    [Fact]
    public async Task A_payroll_422_detail_array_becomes_field_messages()
    {
        const string body = """
        {"detail":[{"loc":["path","pay_run_id"],"msg":"Input should be a valid UUID","type":"uuid_parsing"}]}
        """;

        var error = await Assert.ThrowsAsync<ApiException>(() => GetPayRun(Respond(422, body)));

        Assert.Equal(422, error.StatusCode);
        Assert.Contains("pay_run_id: Input should be a valid UUID", error.Message);
        Assert.Equal(new[] { "Input should be a valid UUID" }, error.Errors!["pay_run_id"]);
    }

    [Fact]
    public async Task A_payroll_409_is_passed_on_as_a_conflict()
    {
        var error = await Assert.ThrowsAsync<ApiException>(
            () => GetPayRun(Respond(409, """{"detail":"Pay run is being recalculated."}""")));

        Assert.Equal(409, error.StatusCode);
        Assert.Equal("Pay run is being recalculated.", error.Message);
    }

    [Fact]
    public async Task A_payroll_5xx_is_a_bad_gateway_that_does_not_leak_upstream_detail()
    {
        var error = await Assert.ThrowsAsync<ApiException>(
            () => GetPayRun(Respond(500, """{"detail":"psycopg2.OperationalError: connection to 10.0.0.5 failed"}""")));

        Assert.Equal(502, error.StatusCode);
        Assert.Contains("returned 500", error.Message);
        Assert.Contains(ErrorMapper.ServerMessage, error.Message);
        Assert.DoesNotContain("psycopg2", error.Message);
    }

    [Theory]
    [InlineData(404, 404, "was not found")]
    [InlineData(401, 401, "rejected the forwarded credentials")]
    [InlineData(403, 403, "rejected the forwarded credentials")]
    public async Task The_documented_payroll_messages_are_unchanged(int upstream, int expected, string text)
    {
        var error = await Assert.ThrowsAsync<ApiException>(() => GetPayRun(Respond(upstream, "{}")));

        Assert.Equal(expected, error.StatusCode);
        Assert.Contains(text, error.Message);
    }

    // --- HMRC client ----------------------------------------------------------

    [Fact]
    public async Task An_hmrc_rejection_leads_with_a_readable_summary_and_keeps_the_body()
    {
        const string body = """{"code":"INVALID_REQUEST","message":"Bad PAYE reference"}""";

        var result = await Submit(request => Hmrc(request, 400, body));

        Assert.Equal(RtiSubmissionStatus.Rejected, result.Status);
        Assert.StartsWith(ErrorMapper.ValidationMessage, result.Detail);
        Assert.Contains("HMRC returned 400", result.Detail);
        Assert.Contains("Bad PAYE reference", result.Detail);
    }

    [Fact]
    public async Task An_hmrc_5xx_is_a_retryable_failure_with_the_server_message()
    {
        var result = await Submit(request => Hmrc(request, 503, "Service Unavailable"));

        Assert.Equal(RtiSubmissionStatus.Failed, result.Status);
        Assert.StartsWith(ErrorMapper.ServerMessage, result.Detail);
    }

    [Fact]
    public async Task An_hmrc_transport_failure_reads_as_a_network_error_not_raw_exception_text()
    {
        var result = await Submit(request => request.RequestUri!.AbsolutePath == "/oauth/token"
            ? Token()
            : throw new HttpRequestException("No such host is known. (test-api.service.hmrc.gov.uk:443)"));

        Assert.Equal(RtiSubmissionStatus.Failed, result.Status);
        Assert.Equal(ErrorMapper.NetworkMessage, result.Detail);
    }

    // --- helpers --------------------------------------------------------------

    private static Func<HttpRequestMessage, HttpResponseMessage> Respond(int status, string body) =>
        _ => new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

    private static Task<PayRunDto> GetPayRun(Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        var http = new HttpClient(new StubHandler(handler)) { BaseAddress = new Uri("http://payroll.test") };
        var client = new PayrollApiClient(http, NullLogger<PayrollApiClient>.Instance);
        return client.GetPayRunAsync(PayRunId, "token", Guid.NewGuid(), CancellationToken.None);
    }

    private static HttpResponseMessage Token() =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"access_token":"t","expires_in":3600}""", Encoding.UTF8, "application/json"),
        };

    // The token request is answered the same way every time; only the RTI call varies.
    private static HttpResponseMessage Hmrc(HttpRequestMessage request, int status, string body) =>
        request.RequestUri!.AbsolutePath == "/oauth/token"
            ? Token()
            : new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };

    private static Task<HmrcSubmissionResult> Submit(Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        var http = new HttpClient(new StubHandler(handler)) { BaseAddress = new Uri("https://test-api.service.hmrc.gov.uk") };
        var client = new HmrcClient(
            http,
            Options.Create(new HmrcOptions { ClientId = "id", ClientSecret = "secret" }),
            new HostingEnvironment { EnvironmentName = Environments.Development },
            NullLogger<HmrcClient>.Instance);

        var submission = new RtiSubmission { SubmissionType = RtiSubmissionType.Fps };
        return client.SubmitAsync(submission, CancellationToken.None);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
