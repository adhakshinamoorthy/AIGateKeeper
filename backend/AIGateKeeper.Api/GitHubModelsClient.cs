using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace AIGateKeeper.Api;

public interface ILLMClient
{
    IAsyncEnumerable<string> StreamAsync(string message, CancellationToken cancellationToken);
}

public sealed class AiServiceException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class GitHubModelsClient(HttpClient client, IOptions<GitHubModelsOptions> options) : ILLMClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly GitHubModelsOptions _options = options.Value;

    public async IAsyncEnumerable<string> StreamAsync(string message, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_options.Endpoint.TrimEnd('/')}/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Content = new StringContent(JsonSerializer.Serialize(new
        {
            model = _options.Model,
            messages = new[] { new { role = "user", content = message } },
            stream = true
        }, JsonOptions), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try { response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { throw new AiServiceException("AI service request failed.", ex); }

        using (response)
        {
            if (!response.IsSuccessStatusCode) throw new AiServiceException($"AI service returned HTTP {(int)response.StatusCode}.");
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var payload = line[5..].Trim();
                if (payload is "[DONE]" or "") continue;
                using var json = JsonDocument.Parse(payload);
                if (json.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0 &&
                    choices[0].TryGetProperty("delta", out var delta) && delta.TryGetProperty("content", out var content) &&
                    content.ValueKind == JsonValueKind.String)
                {
                    var text = content.GetString();
                    if (!string.IsNullOrEmpty(text)) yield return text;
                }
            }
        }
    }
}
