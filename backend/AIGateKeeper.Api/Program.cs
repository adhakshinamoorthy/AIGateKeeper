using AIGateKeeper.Api;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();

builder.Services.AddOptions<GitHubModelsOptions>().BindConfiguration(GitHubModelsOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<RateLimitOptions>().BindConfiguration(RateLimitOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<AuditOptions>().BindConfiguration(AuditOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IGlobalRateLimit, GlobalRateLimit>();
builder.Services.AddSingleton<IRequestLogRepository, PostgresRequestLogRepository>();
builder.Services.AddSingleton<AuditQueue>();
builder.Services.AddSingleton<IAuditQueue>(sp => sp.GetRequiredService<AuditQueue>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<AuditQueue>());
builder.Services.AddHttpClient<ILLMClient, GitHubModelsClient>((sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<GitHubModelsOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
});
builder.Services.AddHealthChecks();
builder.Services.AddProblemDetails();

var app = builder.Build();
app.UseExceptionHandler();
app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto });
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.UseHttpsRedirection();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health/live", () => Results.Ok(new { status = "healthy" }));

app.MapGet("/api/usage", async (IGlobalRateLimit limiter, IRequestLogRepository repository, CancellationToken ct) =>
{
    var window = limiter.Snapshot();
    IReadOnlyList<IpUsage> breakdown = [];
    try { breakdown = await repository.GetBreakdownAsync(window.WindowStart, ct); } catch { /* audit storage is non-critical */ }
    var percent = (int)Math.Round(window.Count * 100d / window.Limit, MidpointRounding.AwayFromZero);
    return Results.Ok(new UsageSnapshot(window.Count, window.Limit, percent, window.WindowSeconds, window.ResetAt, breakdown));
});

app.MapPost("/api/chat", async (ChatRequest input, HttpContext context, IGlobalRateLimit limiter, IAuditQueue audits, ILLMClient llm) =>
{
    var message = input.Message?.Trim();
    if (string.IsNullOrEmpty(message) || message.Length > 4000)
        return Results.BadRequest(new ErrorResponse("invalid_request", "Message must be between 1 and 4000 characters."));

    var window = limiter.Snapshot();
    var ip = context.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "0.0.0.0";
    using var lease = limiter.TryAcquire();
    if (!lease.IsAcquired)
    {
        window = limiter.Snapshot();
        var retry = Math.Max(1, (int)Math.Ceiling((window.ResetAt - TimeProvider.System.GetUtcNow()).TotalSeconds));
        audits.TryWrite(new AuditRecord(ip, TimeProvider.System.GetUtcNow(), "rejected", window.WindowStart));
        context.Response.Headers.RetryAfter = retry.ToString();
        return Results.Json(new { error = "rate_limit_exceeded", message = "The shared usage limit has been reached.", limit = window.Limit, windowSeconds = window.WindowSeconds, resetAt = window.ResetAt, retryAfterSeconds = retry }, statusCode: 429);
    }

    window = limiter.Snapshot();
    audits.TryWrite(new AuditRecord(ip, TimeProvider.System.GetUtcNow(), "allowed", window.WindowStart));
    context.Response.StatusCode = 200;
    context.Response.ContentType = "text/event-stream";
    context.Response.Headers.CacheControl = "no-cache";
    context.Response.Headers.Append("X-Accel-Buffering", "no");
    try
    {
        await foreach (var token in llm.StreamAsync(message, context.RequestAborted))
        {
            await context.Response.WriteAsync($"event: token\ndata: {JsonSerializer.Serialize(new { text = token })}\n\n", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
        }
        await context.Response.WriteAsync("event: done\ndata: {\"finishReason\":\"stop\"}\n\n", context.RequestAborted);
    }
    catch (AiServiceException ex)
    {
        app.Logger.LogWarning(ex, "GitHub Models request failed");
        await context.Response.WriteAsync("event: error\ndata: {\"error\":\"ai_service_unavailable\",\"message\":\"The AI service is temporarily unavailable. Please try again shortly.\"}\n\n", context.RequestAborted);
    }
    return Results.Empty;
});

app.MapFallbackToFile("index.html");
app.Run();

public partial class Program;
