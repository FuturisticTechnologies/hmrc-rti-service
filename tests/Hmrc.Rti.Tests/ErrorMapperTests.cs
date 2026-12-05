using Payroll.Platform;
using Xunit;

namespace Hmrc.Rti.Tests;

/// <summary>
/// The shared mapper's contract: every failure shape becomes one of the standard
/// categories with a readable message, and nothing internal leaks on a 5xx.
/// </summary>
public class ErrorMapperTests
{
    // --- validation ----------------------------------------------------------

    [Fact]
    public void A_fastapi_422_detail_array_becomes_readable_field_messages()
    {
        const string body = """
        {"detail":[
          {"loc":["body","pay_period_id"],"msg":"Field required","type":"missing"},
          {"loc":["body","lines",0,"gross_pay"],"msg":"Input should be a valid number","type":"decimal_parsing"}
        ]}
        """;

        var error = ErrorMapper.FromResponse(422, body);

        Assert.Equal(ErrorCategory.Validation, error.Category);
        Assert.Equal(422, error.StatusCode);
        Assert.Contains("pay_period_id: Field required", error.Message);
        Assert.Contains("lines.0.gross_pay: Input should be a valid number", error.Message);
        Assert.Equal(new[] { "Field required" }, error.FieldErrors!["pay_period_id"]);
        Assert.Equal(new[] { "Input should be a valid number" }, error.FieldErrors["lines.0.gross_pay"]);
    }

    [Fact]
    public void Several_messages_for_one_field_are_kept_together()
    {
        const string body = """
        {"detail":[
          {"loc":["body","email"],"msg":"Too short"},
          {"loc":["body","email"],"msg":"Missing @"}
        ]}
        """;

        var error = ErrorMapper.FromResponse(422, body);

        Assert.Equal(new[] { "Too short", "Missing @" }, error.FieldErrors!["email"]);
    }

    [Fact]
    public void An_array_item_with_no_location_still_contributes_its_message()
    {
        var error = ErrorMapper.FromResponse(422, """{"detail":[{"msg":"Pay run is empty"}]}""");

        Assert.Contains("Pay run is empty", error.Message);
        Assert.Null(error.FieldErrors);
    }

    [Fact]
    public void A_string_detail_is_used_as_written()
    {
        var error = ErrorMapper.FromResponse(400, """{"detail":"Invalid tenant id"}""");

        Assert.Equal(ErrorCategory.Validation, error.Category);
        Assert.Equal("Invalid tenant id", error.Message);
    }

    [Fact]
    public void The_platform_errors_map_is_carried_through()
    {
        const string body = """{"detail":"Request failed validation.","errors":{"employeeId":["Required","Must be a GUID"]}}""";

        var error = ErrorMapper.FromResponse(400, body);

        Assert.Equal("Request failed validation.", error.Message);
        Assert.Equal(new[] { "Required", "Must be a GUID" }, error.FieldErrors!["employeeId"]);
    }

    [Fact]
    public void A_long_list_of_field_errors_is_summarised_with_a_count()
    {
        var items = string.Join(",", Enumerable.Range(1, 8)
            .Select(i => $$"""{"loc":["body","f{{i}}"],"msg":"bad"}"""));

        var error = ErrorMapper.FromResponse(422, $$"""{"detail":[{{items}}]}""");

        Assert.EndsWith("and 3 more.", error.Message);
        Assert.Equal(8, error.FieldErrors!.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<html>Bad Request</html>")]
    [InlineData("[1,2,3]")]
    [InlineData("""{"detail":{"unexpected":"shape"}}""")]
    public void An_unusable_validation_body_falls_back_to_the_generic_message(string? body)
    {
        var error = ErrorMapper.FromResponse(422, body);

        Assert.Equal(ErrorCategory.Validation, error.Category);
        Assert.Equal(ErrorMapper.ValidationMessage, error.Message);
        Assert.Null(error.FieldErrors);
    }

    // --- permission ----------------------------------------------------------

    [Fact]
    public void A_401_asks_the_caller_to_authenticate_when_no_detail_is_given()
    {
        var error = ErrorMapper.FromResponse(401, null);

        Assert.Equal(ErrorCategory.Permission, error.Category);
        Assert.Equal(ErrorMapper.UnauthenticatedMessage, error.Message);
    }

    [Fact]
    public void A_403_says_the_caller_lacks_permission_when_no_detail_is_given()
    {
        var error = ErrorMapper.FromResponse(403, "{}");

        Assert.Equal(ErrorCategory.Permission, error.Category);
        Assert.Equal(ErrorMapper.ForbiddenMessage, error.Message);
    }

    [Fact]
    public void A_permission_detail_the_platform_wrote_is_kept()
    {
        var error = ErrorMapper.FromResponse(403, """{"detail":"Missing permission rti:submit"}""");

        Assert.Equal("Missing permission rti:submit", error.Message);
    }

    // --- conflict ------------------------------------------------------------

    [Fact]
    public void A_409_keeps_its_detail_or_falls_back_to_the_conflict_message()
    {
        Assert.Equal("Submission already accepted.",
            ErrorMapper.FromResponse(409, """{"detail":"Submission already accepted."}""").Message);

        var bare = ErrorMapper.FromResponse(409, null);
        Assert.Equal(ErrorCategory.Conflict, bare.Category);
        Assert.Equal(ErrorMapper.ConflictMessage, bare.Message);
    }

    // --- server --------------------------------------------------------------

    [Theory]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public void A_5xx_never_echoes_the_upstream_detail(int status)
    {
        var error = ErrorMapper.FromResponse(status,
            """{"detail":"psycopg2.OperationalError: password authentication failed for user rti"}""");

        Assert.Equal(ErrorCategory.Server, error.Category);
        Assert.Equal(ErrorMapper.ServerMessage, error.Message);
        Assert.DoesNotContain("psycopg2", error.Message);
    }

    // --- network -------------------------------------------------------------

    [Fact]
    public void A_request_timeout_status_is_a_network_failure()
    {
        var error = ErrorMapper.FromResponse(408, null);

        Assert.Equal(ErrorCategory.Network, error.Category);
        Assert.Equal(ErrorMapper.NetworkMessage, error.Message);
    }

    [Theory]
    [MemberData(nameof(TransportFaults))]
    public void A_transport_fault_is_a_network_failure_with_no_status(Exception fault)
    {
        var error = ErrorMapper.FromException(fault);

        Assert.Equal(ErrorCategory.Network, error.Category);
        Assert.Null(error.StatusCode);
        Assert.Equal(ErrorMapper.NetworkMessage, error.Message);
    }

    public static TheoryData<Exception> TransportFaults() => new()
    {
        new HttpRequestException("Connection refused"),
        new TaskCanceledException("The request was canceled due to the configured timeout."),
        new TimeoutException(),
    };

    // --- exceptions ----------------------------------------------------------

    [Fact]
    public void An_http_exception_carrying_a_status_is_mapped_by_that_status()
    {
        var error = ErrorMapper.FromException(
            new HttpRequestException("nope", null, System.Net.HttpStatusCode.Forbidden));

        Assert.Equal(ErrorCategory.Permission, error.Category);
        Assert.Equal(403, error.StatusCode);
    }

    [Fact]
    public void An_api_exception_keeps_its_message_status_and_field_errors()
    {
        var fields = new Dictionary<string, string[]> { ["periodNumber"] = ["Must be 1-12"] };

        var error = ErrorMapper.FromException(ApiException.BadRequest("Bad period.", fields));

        Assert.Equal(ErrorCategory.Validation, error.Category);
        Assert.Equal(400, error.StatusCode);
        Assert.Equal("Bad period.", error.Message);
        Assert.Same(fields, error.FieldErrors);
    }

    [Fact]
    public void A_server_api_exception_is_not_passed_through()
    {
        var error = ErrorMapper.FromException(ApiException.BadGateway("db host 10.0.0.5 refused"));

        Assert.Equal(ErrorCategory.Server, error.Category);
        Assert.Equal(ErrorMapper.ServerMessage, error.Message);
    }

    [Fact]
    public void An_unexpected_exception_is_a_generic_server_error()
    {
        var error = ErrorMapper.FromException(new InvalidOperationException("secret internal detail"));

        Assert.Equal(ErrorCategory.Server, error.Category);
        Assert.Equal(ErrorMapper.ServerMessage, error.Message);
        Assert.DoesNotContain("secret", error.Message);
    }

    // --- other ---------------------------------------------------------------

    [Theory]
    [InlineData(404, "The requested resource was not found.")]
    [InlineData(429, "Too many requests. Please wait a moment and try again.")]
    [InlineData(418, "The request could not be completed.")]
    public void Other_statuses_get_a_readable_message(int status, string expected)
    {
        var error = ErrorMapper.FromResponse(status, null);

        Assert.Equal(ErrorCategory.Other, error.Category);
        Assert.Equal(expected, error.Message);
    }
}
