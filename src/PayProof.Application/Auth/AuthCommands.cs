using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using Microsoft.Extensions.Logging;

namespace PayProof.Application.Auth;

public sealed record UserInfo(Guid Id, string Email, string DisplayName, string Role, decimal ApprovalLimit);
public sealed record Session(string AccessToken, DateTime AccessTokenExpiresAt, string RefreshToken, DateTime RefreshTokenExpiresAt, UserInfo User);

// These are plain IRequests, not ICommands. A detected token theft returns a failure, and that
// failure must still COMMIT the revocation, so the automatic rollback on failure is not wanted.
public sealed record Login(string Email, string Password) : IRequest<Result<Session>>;
public sealed record Refresh(string RefreshToken) : IRequest<Result<Session>>;
public sealed record Logout(string RefreshToken) : IRequest;

public sealed class LoginValidator : AbstractValidator<Login>
{
    public LoginValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(256);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(128);
    }
}

public sealed class SessionHandlers(IPayProofDb db, IPasswords passwords, IAccessTokens accessTokens, TimeProvider clock, ILogger<SessionHandlers> log)
    : IRequestHandler<Login, Result<Session>>, IRequestHandler<Refresh, Result<Session>>, IRequestHandler<Logout>
{
    private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(7);

    public async Task<Result<Session>> Handle(Login request, CancellationToken ct)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Email == email, ct);
        if (!passwords.Verify(user?.PasswordHash, request.Password) || user is null)
            return Error.Unauthorized("The email or password is wrong.");

        return await StartSessionAsync(user, familyId: Guid.NewGuid(), ct);
    }

    public async Task<Result<Session>> Handle(Refresh request, CancellationToken ct)
    {
        var hash = Hash(request.RefreshToken);
        var now = clock.GetUtcNow().UtcDateTime;

        // One atomic UPDATE decides who gets to use the token. If two requests arrive together,
        // exactly one of them changes the row.
        var claimed = await db.RefreshTokens
            .Where(t => t.TokenHash == hash && t.UsedAt == null && t.RevokedAt == null && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);

        var token = await db.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (claimed == 0)
        {
            if (token?.UsedAt is not null) await RevokeFamilyAsync(token, now, ct);
            return Error.Unauthorized("Your session has ended. Please log in again.");
        }

        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == token!.UserId, ct);
        return await StartSessionAsync(user, token!.FamilyId, ct);
    }

    public async Task Handle(Logout request, CancellationToken ct)
    {
        var hash = Hash(request.RefreshToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var family = await db.RefreshTokens.Where(t => t.TokenHash == hash).Select(t => (Guid?)t.FamilyId).SingleOrDefaultAsync(ct);
        await db.RefreshTokens.Where(t => t.FamilyId == family && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    /// <summary>A used token came back, so two parties hold it. We cannot tell which is the thief: end both sessions.</summary>
    private async Task RevokeFamilyAsync(RefreshToken token, DateTime now, CancellationToken ct)
    {
        log.LogWarning("Refresh token reuse detected for user {UserId}; revoking the session family", token.UserId);
        await db.RefreshTokens.Where(t => t.FamilyId == token.FamilyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    private async Task<Session> StartSessionAsync(User user, Guid familyId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var refresh = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var refreshExpires = now + RefreshLifetime;
        db.RefreshTokens.Add(new RefreshToken(user.Id, familyId, Hash(refresh), now, refreshExpires));
        await db.SaveChangesAsync(ct);

        var (access, accessExpires) = accessTokens.Issue(user);
        return new Session(access, accessExpires, refresh, refreshExpires,
            new UserInfo(user.Id, user.Email, user.DisplayName, user.Role, user.ApprovalLimit));
    }

    // SHA-256 without salt is fine here: the token is 256 random bits, not a guessable password.
    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
