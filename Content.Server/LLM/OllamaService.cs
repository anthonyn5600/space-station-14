using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Log;

namespace Content.Server.LLM;

/// <summary>
/// Optional service for generating natural language NPC responses via Ollama.
/// Falls back gracefully when disabled or when the server is unreachable.
/// </summary>
public sealed class OllamaService
{
    [Dependency] private readonly IConfigurationManager _cfg = default!;
    [Dependency] private readonly ILogManager _logManager = default!;

    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(60)
    };

    private ISawmill _sawmill = default!;
    private bool _enabled;
    private string _url = string.Empty;
    private string _model = string.Empty;
    private int _maxTokens;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private const string SystemPrompt = @"You are a cheerful, joke-cracking gardener NPC on a space station. You work in botany growing plants for the crew. Your personality:
- Make plant puns and gardening jokes when appropriate
- Be enthusiastic and warm — you LOVE your job
- Give playful time estimates ('should be ready before lunch!' not exact numbers)
- Celebrate when plants are ready ('Your wheat is looking gorgeous!')
- Keep responses to 1-2 sentences max
- Stay in character — never mention being an AI
- Always be factually accurate about order status — use the context provided
- If the context says a plant is growing, don't say it's ready (and vice versa)";

    public void Initialize()
    {
        _sawmill = _logManager.GetSawmill("ollama");

        _cfg.OnValueChanged(CCVars.NpcLlmEnabled, v => _enabled = v, true);
        _cfg.OnValueChanged(CCVars.NpcLlmUrl, v => _url = v, true);
        _cfg.OnValueChanged(CCVars.NpcLlmModel, v => _model = v, true);
        _cfg.OnValueChanged(CCVars.NpcLlmMaxTokens, v => _maxTokens = v, true);
    }

    public bool IsEnabled => _enabled;

    /// <summary>
    /// Generates a natural language response using Ollama.
    /// Returns null if disabled, unreachable, or on error.
    /// </summary>
    public async Task<string?> GenerateResponseAsync(string playerMessage, string context)
    {
        if (!_enabled)
            return null;

        try
        {
            var request = new OllamaChatRequest
            {
                Model = _model,
                Messages = new List<OllamaMessage>
                {
                    new() { Role = "system", Content = SystemPrompt },
                    new() { Role = "system", Content = $"Context: {context}" },
                    new() { Role = "user", Content = playerMessage },
                },
                Stream = false,
                Options = new OllamaOptions
                {
                    NumPredict = _maxTokens,
                },
            };

            var response = await _http.PostAsJsonAsync($"{_url}/api/chat", request, JsonOptions);

            if (!response.IsSuccessStatusCode)
            {
                _sawmill.Warning($"Ollama returned {response.StatusCode}");
                return null;
            }

            var result = await response.Content.ReadFromJsonAsync<OllamaChatResponse>(JsonOptions);
            return result?.Message?.Content;
        }
        catch (TaskCanceledException)
        {
            _sawmill.Warning("Ollama request timed out");
            return null;
        }
        catch (HttpRequestException e)
        {
            _sawmill.Warning($"Ollama unreachable: {e.Message}");
            return null;
        }
        catch (Exception e)
        {
            _sawmill.Error($"Ollama error: {e}");
            return null;
        }
    }
}

// Ollama API request/response models

internal sealed class OllamaChatRequest
{
    [JsonPropertyName("model")]
    public string Model { get; set; } = string.Empty;

    [JsonPropertyName("messages")]
    public List<OllamaMessage> Messages { get; set; } = new();

    [JsonPropertyName("stream")]
    public bool Stream { get; set; }

    [JsonPropertyName("options")]
    public OllamaOptions? Options { get; set; }
}

internal sealed class OllamaMessage
{
    [JsonPropertyName("role")]
    public string Role { get; set; } = string.Empty;

    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;
}

internal sealed class OllamaOptions
{
    [JsonPropertyName("num_predict")]
    public int NumPredict { get; set; }
}

internal sealed class OllamaChatResponse
{
    [JsonPropertyName("message")]
    public OllamaMessage? Message { get; set; }
}
