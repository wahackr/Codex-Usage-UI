using System.Text.Json.Nodes;
using CodexUsageWidget.Core;
using Xunit;

namespace CodexUsageWidget.Tests;

// Direct ports of the four tests in test/codex-client.test.cjs.
public class UsageNormalizerTests
{
    [Fact]
    public void NormalizesTheLiveCodexQuotaSnapshot()
    {
        var result = UsageNormalizer.Normalize(JsonNode.Parse("""
        {
          "ordinaryUsageAllowed": true,
          "accountId": "acct",
          "rateLimits": {
            "planType": "plus",
            "primary": { "usedPercent": 30, "windowDurationMins": 300, "resetsAt": 2000 },
            "secondary": { "usedPercent": 9, "windowDurationMins": 10080, "resetsAt": 3000 },
            "credits": { "hasCredits": false, "unlimited": false, "balance": "0" }
          },
          "rateLimitResetCredits": { "availableCount": 1 }
        }
        """), 1000);
        Assert.Equal("plus", result.PlanType);
        Assert.Equal(30, result.Primary!.UsedPercent);
        Assert.Equal(2_000_000, result.Primary.ResetsAtMs);
        Assert.Equal(10080, result.Secondary!.WindowMinutes);
        Assert.Equal(1, result.ResetCredits);
        Assert.Equal(1000, result.FetchedAtMs);
    }

    [Fact]
    public void PrefersTheCodexBucketAndClampsPercentages()
    {
        var result = UsageNormalizer.Normalize(JsonNode.Parse("""
        {
          "rateLimits": { "primary": { "usedPercent": 1, "windowDurationMins": 300 } },
          "rateLimitsByLimitId": { "codex": { "primary": { "usedPercent": 140, "windowDurationMins": 300 } } }
        }
        """));
        Assert.Equal(100, result.Primary!.UsedPercent);
    }

    [Fact]
    public void RejectsAnEmptyResponse()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => UsageNormalizer.Normalize(JsonNode.Parse("{}")));
        Assert.Contains("usage snapshot", error.Message);
    }

    [Fact]
    public void MissingWindowsAreIndividuallyNull()
    {
        var result = UsageNormalizer.Normalize(JsonNode.Parse(
            """{ "rateLimits": { "secondary": { "usedPercent": 15 } } }"""));
        Assert.Null(result.Primary);
        Assert.Equal(15, result.Secondary!.UsedPercent);
    }

    [Fact]
    public void WeeklyOnlyWindowSlotsIntoSecondaryNotTheFiveHourCard()
    {
        // Pro 200 shape: the only window is weekly (10080 mins) and arrives
        // in `primary` with `secondary` null. It must render on the weekly
        // card, leaving the 5-hour card empty.
        var result = UsageNormalizer.Normalize(JsonNode.Parse("""
        {
          "rateLimits": {
            "planType": "pro",
            "primary": { "usedPercent": 10, "windowDurationMins": 10080, "resetsAt": 1796400266 }
          }
        }
        """));
        Assert.Null(result.Primary);
        Assert.Equal(10, result.Secondary!.UsedPercent);
        Assert.Equal(10080, result.Secondary.WindowMinutes);
        Assert.Null(result.Monthly);
    }

    [Fact]
    public void MonthlyOnlyWindowSlotsIntoTheMonthlyCardForFreePlans()
    {
        // Free-plan shape: the only window is ~30 days (43200 mins). It must
        // land on the monthly card with the 5-hour and weekly cards empty.
        var result = UsageNormalizer.Normalize(JsonNode.Parse("""
        {
          "rateLimits": {
            "planType": "free",
            "primary": { "usedPercent": 55, "windowDurationMins": 43200, "resetsAt": 1796400266 }
          }
        }
        """));
        Assert.Null(result.Primary);
        Assert.Null(result.Secondary);
        Assert.Equal(55, result.Monthly!.UsedPercent);
        Assert.Equal(43200, result.Monthly.WindowMinutes);
    }

    [Fact]
    public void MonthlyAndWeeklyWindowsKeepTheirOwnCards()
    {
        var result = UsageNormalizer.Normalize(JsonNode.Parse("""
        {
          "rateLimits": {
            "primary": { "usedPercent": 70, "windowDurationMins": 43200 },
            "secondary": { "usedPercent": 20, "windowDurationMins": 10080 }
          }
        }
        """));
        Assert.Null(result.Primary);
        Assert.Equal(20, result.Secondary!.UsedPercent);
        Assert.Equal(10080, result.Secondary.WindowMinutes);
        Assert.Equal(70, result.Monthly!.UsedPercent);
        Assert.Equal(43200, result.Monthly.WindowMinutes);
    }
}
