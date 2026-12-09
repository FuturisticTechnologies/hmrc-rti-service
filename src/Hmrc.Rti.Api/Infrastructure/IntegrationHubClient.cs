// ---------------------------------------------------------------------------
// Client for the integration hub's outbox. Events are enqueued, never delivered
// directly: the hub's dispatcher owns retries, deduplication and the append-only
// attempt trail that is the evidence of delivery. The caller's bearer token is
// forwarded so the hub enforces tenancy and permissions itself.
// ---------------------------------------------------------------------------
using System.Net.Http.Headers;
using System.Text.Json;
using Payroll.Platform;

namespace Hmrc.Rti.Api.Infrastructure;

public sealed class IntegrationHubOptions
{
    public const string SectionName = "IntegrationHub";

    public string BaseUrl { get; set; } = "http://localhost:8002";
    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>The hub's view of an enqueued event: its id and delivery state.</summary>
public sealed record HubEventDto
{
    public Guid Id { get; init; }
    public string Status { get; init; } = string.Empty;
    public string DedupeKey { get; init; } = string.Empty;
    public int Attempts { get; init; }
    public DateTimeOffset? DeliveredAt { get; init; }
}

public interface IIntegrationHubClient
{
    Task<HubEventDto> EnqueueAsync(
        Guid connectionId, string eventType, string dedupeKey, object payload,
        string bearerToken, Guid tenantId, CancellationToken ct);
}

public sealed class IntegrationHubClient(HttpClient http, ILogger<IntegrationHubClient> logger)
    : IIntegrationHubClient
{
    public async Task<HubEventDto> EnqueueAsync(
        Guid connectionId, string eventType, string dedupeKey, object payload,
        string bearerToken, Guid tenantId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/events")
        {
            Content = JsonContent.Create(
                new { connection_id = connectionId, event_type = eventType, dedupe_key = dedupeKey, payload },
                options: PayrollApiClient.Json),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        request.Headers.TryAddWithoutValidation("X-Tenant-ID", tenantId.ToString());

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogError(ex, "integration_hub.unreachable {DedupeKey}", dedupeKey);
            throw ApiException.BadGateway("The integration hub is unreachable.");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new ApiException((int)response.StatusCode,
                    $"The integration hub returned {(int)response.StatusCode} when enqueueing the schedule.");
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            return JsonSerializer.Deserialize<HubEventDto>(body, PayrollApiClient.Json)
                   ?? throw ApiException.BadGateway("The integration hub returned an empty event.");
        }
    }
}
