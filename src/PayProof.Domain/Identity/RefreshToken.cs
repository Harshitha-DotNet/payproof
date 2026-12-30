namespace PayProof.Domain.Identity;

/// <summary>
/// One link in a chain ("family") of refresh tokens. Only the hash is stored, so a stolen
/// database backup does not contain usable tokens.
/// </summary>
public sealed class RefreshToken
{
    private RefreshToken() { } // EF Core

    public RefreshToken(Guid userId, Guid familyId, byte[] tokenHash, DateTime now, DateTime expiresAt)
    {
        UserId = userId;
        FamilyId = familyId;
        TokenHash = tokenHash;
        CreatedAt = now;
        ExpiresAt = expiresAt;
    }

    public long Id { get; private set; }
    public Guid UserId { get; private set; }
    public Guid FamilyId { get; private set; }
    public byte[] TokenHash { get; private set; } = [];
    public DateTime CreatedAt { get; private set; }
    public DateTime ExpiresAt { get; private set; }
    public DateTime? UsedAt { get; private set; }
    public DateTime? RevokedAt { get; private set; }
}
