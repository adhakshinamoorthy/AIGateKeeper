using System.ComponentModel.DataAnnotations;

namespace AIGateKeeper.Api;

public sealed class GitHubModelsOptions
{
    public const string SectionName = "GitHubModels";
    [Required, Url] public string Endpoint { get; init; } = "https://models.github.ai/inference";
    [Required] public string Model { get; init; } = "openai/gpt-4o-mini";
    [Required] public string Token { get; init; } = string.Empty;
    [Range(5, 300)] public int TimeoutSeconds { get; init; } = 60;
}

public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimit";
    [Range(1, 10000)] public int PermitLimit { get; init; } = 15;
    [Range(1, 3600)] public int WindowSeconds { get; init; } = 60;
}

public sealed class AuditOptions
{
    public const string SectionName = "Audit";
    [Range(1, 3650)] public int RetentionDays { get; init; } = 30;
    [Range(10, 100000)] public int QueueCapacity { get; init; } = 1000;
}
