using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace PayProof.Infrastructure.Ai;

/// <summary>
/// A stand-in for an embedding model. Each word adds 1 to a position chosen by its hash, so texts
/// that share words get similar vectors. It matches words, not meaning: "cost" does not find "price".
/// </summary>
public sealed partial class OfflineEmbeddings : IEmbeddingGenerator<string, Embedding<float>>
{
    [GeneratedRegex("[a-z]{3,}")] private static partial Regex Words();

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken ct = default) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(v => new Embedding<float>(ToVector(v)))));

    private static float[] ToVector(string text)
    {
        var vector = new float[AiOptions.EmbeddingSize];
        vector[0] = 0.01f; // never all zeros, because cosine distance divides by the length
        foreach (Match word in Words().Matches(text.ToLowerInvariant()))
            vector[Bucket(word.Value.TrimEnd('s'))] += 1;
        return vector;
    }

    // FNV-1a. string.GetHashCode() changes every time the program starts, so stored vectors would be useless.
    private static int Bucket(string word)
    {
        var hash = 2166136261u;
        foreach (var c in word) hash = unchecked((hash ^ c) * 16777619u);
        return (int)(hash % AiOptions.EmbeddingSize);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
