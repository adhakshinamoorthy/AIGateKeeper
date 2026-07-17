namespace AIGateKeeper.Api;

public sealed record ChatRequest(string? Message, string? ConversationId);
public sealed record IpUsage(string IpMasked, long Hits);
public sealed record UsageSnapshot(int Count, int Limit, int Percent, int WindowSeconds, DateTimeOffset ResetAt, IReadOnlyList<IpUsage> Breakdown);
public sealed record AuditRecord(string IpAddress, DateTimeOffset RequestedAt, string Outcome, DateTimeOffset WindowStart);
public sealed record ErrorResponse(string Error, string Message);
