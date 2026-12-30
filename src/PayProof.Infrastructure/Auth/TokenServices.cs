using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PayProof.Application.Abstractions;
using PayProof.Domain.Identity;

namespace PayProof.Infrastructure.Auth;

public sealed class JwtOptions
{
    public string Key { get; set; } = "";
    public string Issuer { get; set; } = "payproof";
    public string Audience { get; set; } = "payproof-web";
    public int LifetimeMinutes { get; set; } = 10;

    public SymmetricSecurityKey SigningKey() =>
        Encoding.UTF8.GetByteCount(Key) >= 32
            ? new(Encoding.UTF8.GetBytes(Key))
            : throw new InvalidOperationException("Jwt:Key must be at least 32 bytes. Set the Jwt__Key environment variable.");
}

public sealed class AccessTokens(JwtOptions options, TimeProvider clock) : IAccessTokens
{
    public (string Token, DateTime ExpiresAt) Issue(User user)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(options.LifetimeMinutes);
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = options.Issuer,
            Audience = options.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            Subject = new ClaimsIdentity([new("sub", user.Id.ToString()), new("name", user.DisplayName), new("role", user.Role)]),
            SigningCredentials = new SigningCredentials(options.SigningKey(), SecurityAlgorithms.HmacSha256)
        });
        return (token, expires);
    }
}

public sealed class Passwords : IPasswords
{
    private static readonly PasswordHasher<object> Hasher = new(); // PBKDF2 with a random salt
    private static readonly string UnusedHash = Hasher.HashPassword(new(), Guid.NewGuid().ToString());

    public string Hash(string password) => Hasher.HashPassword(new(), password);

    public bool Verify(string? hash, string password) =>
        Hasher.VerifyHashedPassword(new(), hash ?? UnusedHash, password) != PasswordVerificationResult.Failed && hash is not null;
}
