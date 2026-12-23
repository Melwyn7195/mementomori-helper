using System.Net;
using System.Text;

namespace MementoMori.Api.Reroll;

public enum RerollMatchType
{
    None,
    NearMiss,
    Target,
    TestLink
}

public sealed record TargetRequirement(long CharacterId, string DisplayName, int MinCount);

public sealed class TargetRule
{
    public IReadOnlyList<IReadOnlyList<TargetRequirement>> OrClauses { get; }

    public IReadOnlyList<TargetRequirement> DistinctTargets { get; }

    public TargetRule(IReadOnlyList<IReadOnlyList<TargetRequirement>> orClauses)
    {
        OrClauses = orClauses;
        DistinctTargets = orClauses
            .SelectMany(c => c)
            .GroupBy(t => t.CharacterId)
            .Select(g => g.OrderByDescending(x => x.MinCount).First())
            .ToList();
    }

    public bool IsSatisfied(IReadOnlyDictionary<long, int> counts)
    {
        if (OrClauses.Count == 0) return false;
        return OrClauses.Any(andClause =>
            andClause.All(req => counts.GetValueOrDefault(req.CharacterId) >= req.MinCount));
    }

    public string Describe()
    {
        return string.Join(" OR ", OrClauses.Select(andClause =>
            string.Join(" + ", andClause.Select(r => $"{r.DisplayName}(id={r.CharacterId}):>={r.MinCount}"))));
    }
}

public sealed record CharacterCopySummary(
    long CharacterId,
    string Name,
    CharacterRarityFlags Rarity,
    int TotalCopies,
    int RosterCopies,
    int DrawnCopies,
    long FragmentCount);

public sealed record GachaRateEntry(
    long CharacterId,
    string Name,
    CharacterRarityFlags Rarity,
    double NormalRate,
    double SpecialRate);

public sealed record RarityRateEntry(
    CharacterRarityFlags Rarity,
    double NormalRate,
    double SpecialRate);

public sealed record GachaTicketBalance(
    ItemType ItemType,
    long ItemId,
    string Name,
    long Count);

public sealed record PullResourceSnapshot(
    long FreeDiamonds,
    long PaidDiamonds,
    IReadOnlyList<GachaTicketBalance> GachaTickets)
{
    public long TotalDiamonds => FreeDiamonds + PaidDiamonds;
    public long TotalGachaTickets => GachaTickets.Sum(t => t.Count);

    public string Format()
    {
        var tickets = GachaTickets.Count == 0
            ? "none"
            : string.Join(", ", GachaTickets.Select(t => $"{t.ItemType}({t.ItemId}) '{t.Name}' x{t.Count}"));
        return $"Diamonds(Free={FreeDiamonds}, Paid={PaidDiamonds}, Total={TotalDiamonds}) | GachaTickets(Total={TotalGachaTickets}): [{tickets}]";
    }
}

public sealed class PlatinumRateSummary
{
    public long GachaCaseId { get; init; }
    public string BannerName { get; init; } = string.Empty;
    public long ButtonId { get; init; }
    public int TotalPoolSize { get; init; }
    public int SrCharacterCount { get; init; }
    public double SrNormalRateSum { get; init; }
    public double SrSpecialRateSum { get; init; }
    public List<RarityRateEntry> RarityRates { get; init; } = new();
    public List<GachaRateEntry> TargetRates { get; init; } = new();
}

public sealed class RerollAttemptResult
{
    public int AttemptNumber { get; init; }
    public bool Success { get; init; }
    public string? Error { get; init; }
    public HttpStatusCode? HttpStatusCode { get; init; }
    public TimeSpan? RetryAfter { get; init; }
    public bool IsRateLimited => HttpStatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests;
    public RerollMatchType MatchType { get; init; }
    public long WorldId { get; init; }
    public long UserId { get; init; }
    public long PlayerId { get; init; }
    public string ClientKey { get; init; } = string.Empty;
    public string? LinkPassword { get; init; }
    public bool Linked { get; init; }
    public bool LinkVerified { get; init; }
    public TimeSpan Elapsed { get; init; }
    public int HttpRequestCount { get; init; }
    public int TutorialGachaPulls { get; init; }
    public int PlatinumGachaPulls { get; init; }
    public Dictionary<long, int> CharacterCounts { get; init; } = new();
    public List<CharacterCopySummary> TargetSummaries { get; init; } = new();
    public List<CharacterCopySummary> PulledSrs { get; init; } = new();
    public PlatinumRateSummary? PlatinumRates { get; init; }
    public PullResourceSnapshot? ResourcesBeforePlatinum { get; init; }
    public PullResourceSnapshot? ResourcesAfterPlatinum { get; init; }
}

public sealed class LinkedAccountOutputRecord
{
    public DateTimeOffset TimestampUtc { get; init; }
    public string MatchType { get; init; } = string.Empty;
    public long WorldId { get; init; }
    public long UserId { get; init; }
    public long PlayerId { get; init; }
    public string ClientKey { get; init; } = string.Empty;
    public string LinkPassword { get; init; } = string.Empty;
    public bool LinkVerified { get; init; }
    public int AttemptNumber { get; init; }
    public double ElapsedSeconds { get; init; }
    public int HttpRequestCount { get; init; }
    public int PlatinumPulls { get; init; }
    public Dictionary<string, int> TargetCounts { get; init; } = new();
    public List<string> PulledSrs { get; init; } = new();
}
