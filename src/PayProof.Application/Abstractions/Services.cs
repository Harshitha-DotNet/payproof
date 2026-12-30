namespace PayProof.Application.Abstractions;

/// <summary>Marks a request that changes data. TransactionBehavior wraps these in a transaction.</summary>
public interface ICommand<out TResponse> : IRequest<TResponse>;

public interface ICurrentUser
{
    Guid Id { get; }
    string Name { get; }
}

public interface IFileStore
{
    Task<string> SaveAsync(Stream content, CancellationToken ct);
    Task<Stream> OpenAsync(string key, CancellationToken ct);
}

public interface IPasswords
{
    string Hash(string password);
    /// <summary>Takes the same time whether or not the user exists, so timing does not reveal valid emails.</summary>
    bool Verify(string? hash, string password);
}

public interface IAccessTokens
{
    (string Token, DateTime ExpiresAt) Issue(User user);
}
