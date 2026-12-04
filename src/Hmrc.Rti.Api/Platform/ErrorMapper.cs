// ---------------------------------------------------------------------------
// One place that turns a failure into a message a person can read.
//
// Failures reach this service in several shapes: the platform's own
// {"detail": "...", "errors": {...}} envelope, FastAPI's 422 where "detail" is an
// ARRAY of {loc, msg, type}, a bare status with an empty or non-JSON body, and
// transport faults (connection refused, timeout) that have no response at all.
// Callers used to print whichever raw text they happened to have; this maps all
// of them onto five categories with a stable, readable message.
//
// Server-side (5xx) detail is never passed through: it can carry internals, so
// those always get the generic message. The detail is still in the logs.
// ---------------------------------------------------------------------------
using System.Text.Json;

namespace Payroll.Platform;

public enum ErrorCategory
{
    Validation,
    Permission,
    Conflict,
    Server,
    Network,

    /// <summary>Anything else, e.g. 404 or 429. The message is still readable.</summary>
    Other,
}

/// <param name="Category">Which of the standard failure kinds this is.</param>
/// <param name="StatusCode">The HTTP status, or null for a failure with no response.</param>
/// <param name="Message">A readable, single-sentence-ish message safe to show to a user.</param>
/// <param name="FieldErrors">Per-field messages keyed by field path, when the failure named fields.</param>
public sealed record MappedError(
    ErrorCategory Category,
    int? StatusCode,
    string Message,
    IReadOnlyDictionary<string, string[]>? FieldErrors = null);

public static class ErrorMapper
{
    public const string ValidationMessage = "The request contains invalid data.";
    public const string UnauthenticatedMessage = "Authentication is required or your session has expired.";
    public const string ForbiddenMessage = "You do not have permission to perform this action.";
    public const string ConflictMessage = "The request conflicts with the current state of the resource.";
    public const string ServerMessage = "The service hit an unexpected error. Please try again later.";
    public const string NetworkMessage = "The service could not be reached. Check the connection and try again.";
    public const string NotFoundMessage = "The requested resource was not found.";
    public const string RateLimitedMessage = "Too many requests. Please wait a moment and try again.";
    public const string UnknownMessage = "The request could not be completed.";

    // How many field messages are folded into the one-line summary.
    private const int MaxSummarisedFields = 5;

    // FastAPI prefixes "loc" with where the value came from; that is noise to a reader.
    private static readonly HashSet<string> LocationPrefixes =
        new(StringComparer.OrdinalIgnoreCase) { "body", "query", "path", "header", "cookie" };

    /// <summary>Maps an HTTP failure response. <paramref name="body"/> may be null, empty or not JSON.</summary>
    public static MappedError FromResponse(int statusCode, string? body)
    {
        var category = Categorise(statusCode);
        var parsed = ParseBody(body);

        switch (category)
        {
            case ErrorCategory.Server:
            case ErrorCategory.Network:
                // Never echo upstream internals for these.
                return new MappedError(category, statusCode, GenericMessage(category, statusCode));

            case ErrorCategory.Validation:
                return new MappedError(category, statusCode, ValidationText(parsed), parsed.FieldErrors);

            default:
                var message = !string.IsNullOrWhiteSpace(parsed.Detail)
                    ? parsed.Detail!
                    : GenericMessage(category, statusCode);
                return new MappedError(category, statusCode, message, parsed.FieldErrors);
        }
    }

    /// <summary>Maps a failure that produced no response, or one thrown inside this service.</summary>
    public static MappedError FromException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return exception switch
        {
            // Already carries a status and a deliberately written message.
            ApiException api => FromApiException(api),
            HttpRequestException { StatusCode: { } status } => FromResponse((int)status, null),
            HttpRequestException or TimeoutException or TaskCanceledException =>
                new MappedError(ErrorCategory.Network, null, NetworkMessage),
            _ => new MappedError(ErrorCategory.Server, null, ServerMessage),
        };
    }

    private static MappedError FromApiException(ApiException api)
    {
        var category = Categorise(api.StatusCode);
        if (category is ErrorCategory.Server or ErrorCategory.Network)
        {
            return new MappedError(category, api.StatusCode, GenericMessage(category, api.StatusCode));
        }

        var message = string.IsNullOrWhiteSpace(api.Message)
            ? GenericMessage(category, api.StatusCode)
            : api.Message;
        return new MappedError(category, api.StatusCode, message, api.Errors);
    }

    internal static ErrorCategory Categorise(int statusCode) => statusCode switch
    {
        400 or 422 => ErrorCategory.Validation,
        401 or 403 => ErrorCategory.Permission,
        409 => ErrorCategory.Conflict,
        408 => ErrorCategory.Network,
        >= 500 => ErrorCategory.Server,
        _ => ErrorCategory.Other,
    };

    private static string GenericMessage(ErrorCategory category, int statusCode) => category switch
    {
        ErrorCategory.Validation => ValidationMessage,
        ErrorCategory.Permission => statusCode == 401 ? UnauthenticatedMessage : ForbiddenMessage,
        ErrorCategory.Conflict => ConflictMessage,
        ErrorCategory.Server => ServerMessage,
        ErrorCategory.Network => NetworkMessage,
        _ => statusCode switch
        {
            404 => NotFoundMessage,
            429 => RateLimitedMessage,
            _ => UnknownMessage,
        },
    };

    private static string ValidationText(ParsedBody parsed)
    {
        // A written detail string wins: the platform already phrased it for people.
        if (!string.IsNullOrWhiteSpace(parsed.Detail))
        {
            return parsed.Detail!;
        }

        var lines = parsed.Messages;
        if (lines.Count == 0)
        {
            return ValidationMessage;
        }

        var shown = lines.Take(MaxSummarisedFields);
        var summary = $"{ValidationMessage} {string.Join("; ", shown)}";
        return lines.Count > MaxSummarisedFields
            ? $"{summary}; and {lines.Count - MaxSummarisedFields} more."
            : summary;
    }

    // --- body parsing --------------------------------------------------------

    private sealed record ParsedBody(
        string? Detail,
        IReadOnlyList<string> Messages,
        IReadOnlyDictionary<string, string[]>? FieldErrors)
    {
        public static readonly ParsedBody Empty = new(null, [], null);
    }

    private static ParsedBody ParseBody(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return ParsedBody.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ParsedBody.Empty;
            }

            string? detail = null;
            var messages = new List<string>();
            var fields = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            if (doc.RootElement.TryGetProperty("detail", out var detailEl))
            {
                switch (detailEl.ValueKind)
                {
                    case JsonValueKind.String:
                        detail = detailEl.GetString();
                        break;
                    case JsonValueKind.Array:
                        foreach (var item in detailEl.EnumerateArray())
                        {
                            ReadDetailItem(item, messages, fields);
                        }

                        break;
                }
            }

            if (doc.RootElement.TryGetProperty("errors", out var errorsEl)
                && errorsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in errorsEl.EnumerateObject())
                {
                    foreach (var msg in ReadMessages(prop.Value))
                    {
                        Add(fields, prop.Name, msg);
                        messages.Add($"{prop.Name}: {msg}");
                    }
                }
            }

            return new ParsedBody(
                detail,
                messages,
                fields.Count == 0
                    ? null
                    : fields.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal));
        }
        catch (JsonException)
        {
            // Not JSON (an HTML gateway page, plain text): fall back to the generic message.
            return ParsedBody.Empty;
        }
    }

    // One element of FastAPI's detail array: {"loc": ["body", "field"], "msg": "...", "type": "..."}.
    private static void ReadDetailItem(
        JsonElement item, List<string> messages, Dictionary<string, List<string>> fields)
    {
        if (item.ValueKind == JsonValueKind.String)
        {
            var text = item.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                messages.Add(text);
            }

            return;
        }

        if (item.ValueKind != JsonValueKind.Object
            || !item.TryGetProperty("msg", out var msgEl)
            || msgEl.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(msgEl.GetString()))
        {
            return;
        }

        var msg = msgEl.GetString()!;
        var field = item.TryGetProperty("loc", out var locEl) ? FieldPath(locEl) : null;

        if (string.IsNullOrEmpty(field))
        {
            messages.Add(msg);
            return;
        }

        Add(fields, field, msg);
        messages.Add($"{field}: {msg}");
    }

    private static string? FieldPath(JsonElement loc)
    {
        if (loc.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (var segment in loc.EnumerateArray())
        {
            var text = segment.ValueKind switch
            {
                JsonValueKind.String => segment.GetString(),
                JsonValueKind.Number => segment.GetRawText(),
                _ => null,
            };

            if (!string.IsNullOrEmpty(text))
            {
                parts.Add(text);
            }
        }

        if (parts.Count > 0 && LocationPrefixes.Contains(parts[0]))
        {
            parts.RemoveAt(0);
        }

        return parts.Count == 0 ? null : string.Join(".", parts);
    }

    private static IEnumerable<string> ReadMessages(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                yield return text;
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                {
                    yield return item.GetString()!;
                }
            }
        }
    }

    private static void Add(Dictionary<string, List<string>> fields, string field, string message)
    {
        if (!fields.TryGetValue(field, out var list))
        {
            fields[field] = list = [];
        }

        list.Add(message);
    }
}
