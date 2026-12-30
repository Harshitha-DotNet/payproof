using Microsoft.Data.SqlTypes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using PayProof.Application.Extraction;
using PayProof.Application.Investigations;
using PayProof.Infrastructure.Persistence;

namespace PayProof.Infrastructure.Ai;

/// <summary>
/// The "retrieval" in retrieval-augmented generation. Contracts are cut into paragraphs, each
/// paragraph becomes a vector, and a question finds the paragraphs with the nearest vectors.
/// </summary>
public sealed class ContractLibrary(PayProofDbContext db, IEmbeddingGenerator<string, Embedding<float>> embeddings) : IContractLibrary
{
    public async Task<IReadOnlyList<ContractPassage>> SearchAsync(long supplierId, string question, int count, CancellationToken ct)
    {
        var vector = new SqlVector<float>(await embeddings.GenerateVectorAsync(question, cancellationToken: ct));
        // The supplier filter runs first. It keeps other suppliers' terms private and leaves so few
        // rows that an exact comparison is fast enough without a vector index.
        return await db.ContractChunks.AsNoTracking()
            .Where(c => c.SupplierId == supplierId)
            .OrderBy(c => EF.Functions.VectorDistance("cosine", c.Embedding, vector))
            .Take(count)
            .Select(c => new ContractPassage(c.DocumentName, c.PageNumber, c.Text)).ToListAsync(ct);
    }

    public async Task<bool> ContainsAsync(long supplierId, Citation citation, CancellationToken ct)
    {
        var texts = await db.ContractChunks.AsNoTracking()
            .Where(c => c.SupplierId == supplierId && c.DocumentName == citation.DocumentName && c.PageNumber == citation.Page)
            .Select(c => c.Text).ToListAsync(ct);
        var quote = ExtractionVerifier.Squash(citation.Quote);
        return texts.Any(t => ExtractionVerifier.Squash(t).Contains(quote, StringComparison.Ordinal));
    }

    public async Task<int> AddAsync(long supplierId, string documentName, IReadOnlyList<string> pages, CancellationToken ct)
    {
        var passages = pages.SelectMany((text, i) => text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(paragraph => (Page: i + 1, Text: paragraph))).ToList();
        var vectors = await embeddings.GenerateAsync(passages.Select(p => p.Text), cancellationToken: ct);
        db.ContractChunks.AddRange(passages.Select((p, i) => new ContractChunk
        {
            SupplierId = supplierId, DocumentName = documentName, PageNumber = p.Page, Text = p.Text,
            Embedding = new SqlVector<float>(vectors[i].Vector)
        }));
        return await db.SaveChangesAsync(ct);
    }
}
