namespace PayProof.Infrastructure.Ai;

/// <summary>
/// Provider "Offline" (the default) needs no key and no internet: it uses text patterns and word
/// matching, NOT a language model. Provider "OpenAI" works with any OpenAI-compatible endpoint:
/// OpenAI, Azure OpenAI (https://NAME.openai.azure.com/openai/v1/) or Ollama (http://localhost:11434/v1).
/// </summary>
public sealed class AiOptions
{
    public string Provider { get; set; } = "Offline";
    public string? Endpoint { get; set; }
    public string? ApiKey { get; set; }
    public string ChatModel { get; set; } = "";
    public string EmbeddingModel { get; set; } = "";
    public bool UsesModel => !string.Equals(Provider, "Offline", StringComparison.OrdinalIgnoreCase);
    public const int EmbeddingSize = 768; // must equal the vector(768) column
}
