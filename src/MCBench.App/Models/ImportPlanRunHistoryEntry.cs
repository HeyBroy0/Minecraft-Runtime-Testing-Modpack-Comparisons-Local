namespace MCBench.Models;

public sealed record ImportPlanRunHistoryEntry(
    string RunId,
    string PlanId,
    string PlanName,
    string Status,
    DateTimeOffset StartedUtc,
    DateTimeOffset? CompletedUtc,
    string ResultsDirectory);
