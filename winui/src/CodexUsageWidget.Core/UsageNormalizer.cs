using System.Globalization;
using System.Text.Json.Nodes;

namespace CodexUsageWidget.Core;

// Port of normalizeUsage() in src/codex-client.cjs: prefer the codex
// bucket, clamp percentages to 0..100, and convert reset seconds to ms.
public static class UsageNormalizer
{
    public static UsageSnapshot Normalize(JsonNode? result, long? nowMs = null)
    {
        var rate = result?["rateLimitsByLimitId"]?["codex"] ?? result?["rateLimits"];
        if (rate is null) throw new InvalidOperationException("Codex did not return a usage snapshot");

        // The API returns the active window in `primary` and leaves
        // `secondary` null when the plan has no 5-hour limit (e.g. Pro 200,
        // whose only window is weekly). Slot by windowDurationMins so the UI
        // always labels windows correctly: ~300-minute windows are the 5-hour
        // card, ~30-day windows are the monthly card (free plan), and the
        // rest are weekly. A plan with several windows keeps them separate;
        // cards without a matching window stay empty and are hidden in the UI.
        var fiveHour = new List<UsageWindow>();
        var weekly = new List<UsageWindow>();
        var monthly = new List<UsageWindow>();
        foreach (var window in new[] { Window(rate["primary"]), Window(rate["secondary"]) })
        {
            if (window is null) continue;
            if (IsFiveHour(window.WindowMinutes)) fiveHour.Add(window);
            else if (IsMonthly(window.WindowMinutes)) monthly.Add(window);
            else weekly.Add(window);
        }

        return new UsageSnapshot
        {
            Source = "live",
            FetchedAtMs = nowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            AccountId = result?["accountId"]?.ToString(),
            PlanType = rate["planType"]?.ToString() ?? "unknown",
            OrdinaryUsageAllowed = Bool(result?["ordinaryUsageAllowed"]),
            Primary = fiveHour.Count > 0 ? fiveHour[0] : null,
            Secondary = weekly.Count > 0 ? weekly[0] : null,
            Monthly = monthly.Count > 0 ? monthly[0] : null,
            Credits = Credits(rate["credits"]),
            ResetCredits = (int)ToNumber(result?["rateLimitResetCredits"]?["availableCount"]),
            ReachedType = rate["rateLimitReachedType"]?.ToString(),
        };
    }

    // 5-hour windows are reported as 300 minutes; allow a small drift in case
    // the API reports an adjusted window length.
    private static bool IsFiveHour(int? minutes) =>
        minutes is not null && minutes.Value >= 240 && minutes.Value <= 360;

    // Monthly windows are reported as 43200 minutes (30 days); allow a few
    // days of drift for plans whose cycle length differs slightly.
    private static bool IsMonthly(int? minutes) =>
        minutes is not null && minutes.Value >= 40320 && minutes.Value <= 44640;

    private static UsageWindow? Window(JsonNode? value)
    {
        if (value is null) return null;
        var used = Math.Max(0, Math.Min(100, ToNumber(value["usedPercent"])));
        int? minutes = TryNumber(value["windowDurationMins"], out int minutesValue) ? minutesValue : null;
        long? resetsAt = TryNumber(value["resetsAt"], out long resetsValue) ? resetsValue * 1000 : null;
        return new UsageWindow(used, minutes, resetsAt);
    }

    private static CreditsInfo? Credits(JsonNode? node)
    {
        if (node is null) return null;
        return new CreditsInfo(Bool(node["hasCredits"]), Bool(node["unlimited"]), node["balance"]?.ToString());
    }

    private static bool? Bool(JsonNode? node)
    {
        return node is JsonValue json && json.TryGetValue(out bool value) ? value : null;
    }

    private static bool TryNumber<T>(JsonNode? node, out T value) where T : struct
    {
        value = default;
        return node is JsonValue json && json.TryGetValue(out value);
    }

    // Number(value.usedPercent) || 0 in the Node client: anything that is
    // not a finite number becomes 0.
    private static double ToNumber(JsonNode? node)
    {
        if (node is not JsonValue value) return 0;
        if (value.TryGetValue(out double number)) return double.IsFinite(number) ? number : 0;
        if (value.TryGetValue(out string? text)
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return double.IsFinite(parsed) ? parsed : 0;
        }
        return 0;
    }
}
