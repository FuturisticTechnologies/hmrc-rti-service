// ---------------------------------------------------------------------------
// Amending FPS support (SNOV-296).
//
// An accepted FPS is never mutated. A correction is a further FPS carrying the
// revised year-to-date position, stamped with a pointer to what it amends, plus
// a comparison against the original so the audit trail says which pay run and
// worker figures changed.
// ---------------------------------------------------------------------------
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hmrc.Rti.Api.Application;

public static class FpsAmendment
{
    private const int MaxListed = 15;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Adds an "amendment" block to a built FPS payload. Non-amending FPS payloads are unchanged.</summary>
    public static string Stamp(string payload, Guid amendsSubmissionId, string? amendsHmrcSubmissionId, string reason)
    {
        var node = JsonNode.Parse(payload)!.AsObject();
        node["amendment"] = new JsonObject
        {
            ["amendsSubmissionId"] = amendsSubmissionId,
            ["amendsHmrcSubmissionId"] = amendsHmrcSubmissionId,
            ["reason"] = reason,
        };
        return node.ToJsonString(Json);
    }

    /// <summary>
    /// Lists the pay run totals and per-worker figures that differ between two FPS
    /// payloads. Empty when the revised position is identical to the original.
    /// </summary>
    public static IReadOnlyList<string> Diff(string originalPayload, string revisedPayload)
    {
        var a = JsonNode.Parse(originalPayload)!.AsObject();
        var b = JsonNode.Parse(revisedPayload)!.AsObject();
        var changes = new List<string>();

        Compare(changes, "payRun", a["totals"], b["totals"]);

        var before = Workers(a);
        var after = Workers(b);
        foreach (var id in before.Keys.Union(after.Keys).Order(StringComparer.Ordinal))
        {
            before.TryGetValue(id, out var x);
            after.TryGetValue(id, out var y);
            if (x is null || y is null)
            {
                changes.Add($"worker {id}: {(x is null ? "added" : "removed")}");
                continue;
            }

            Compare(changes, $"worker {id} pay", x["pay"], y["pay"]);
            Compare(changes, $"worker {id} paye", x["paye"], y["paye"]);
            Compare(changes, $"worker {id} ni", x["nationalInsurance"], y["nationalInsurance"]);
        }

        return changes;
    }

    /// <summary>One-line, bounded summary of <see cref="Diff"/> for an audit event.</summary>
    public static string Summarise(IReadOnlyList<string> changes) =>
        string.Join("; ", changes.Take(MaxListed)) +
        (changes.Count > MaxListed ? $"; and {changes.Count - MaxListed} more." : ".");

    private static Dictionary<string, JsonObject> Workers(JsonObject payload) =>
        (payload["employees"]?.AsArray() ?? [])
        .Select(e => e!.AsObject())
        .ToDictionary(e => e["payrollId"]!.GetValue<string>(), e => e);

    private static void Compare(List<string> changes, string scope, JsonNode? before, JsonNode? after)
    {
        var x = before?.AsObject();
        var y = after?.AsObject();
        if (x is null || y is null)
        {
            return;
        }

        foreach (var (key, value) in y)
        {
            var old = x[key]?.ToJsonString();
            var now = value?.ToJsonString();
            if (old != now)
            {
                changes.Add($"{scope}.{key} {old ?? "null"} -> {now ?? "null"}");
            }
        }
    }
}
