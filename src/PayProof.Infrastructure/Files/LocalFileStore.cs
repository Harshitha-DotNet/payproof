using PayProof.Application.Abstractions;

namespace PayProof.Infrastructure.Files;

/// <summary>Keeps files in a folder that the API and worker share. Names are generated, never taken from the user.</summary>
public sealed class LocalFileStore(string root) : IFileStore
{
    public async Task<string> SaveAsync(Stream content, CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        var key = $"{Guid.NewGuid():N}.pdf";
        await using var file = File.Create(Path.Combine(root, key));
        await content.CopyToAsync(file, ct);
        return key;
    }

    public Task<Stream> OpenAsync(string key, CancellationToken ct) =>
        Task.FromResult<Stream>(File.OpenRead(Path.Combine(root, Path.GetFileName(key))));
}
