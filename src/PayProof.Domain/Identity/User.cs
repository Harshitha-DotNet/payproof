namespace PayProof.Domain.Identity;

public static class Roles
{
    public const string Clerk = "Clerk";
    public const string Approver = "Approver";
    public const string Treasury = "Treasury";
    public const string Auditor = "Auditor";
    public const string Admin = "Admin";
}

/// <summary>Each user has exactly one role. That keeps the separation of duties easy to check.</summary>
public sealed class User
{
    private User() { } // EF Core

    public User(string email, string displayName, string role, decimal approvalLimit)
    {
        Id = Guid.CreateVersion7();
        Email = email.Trim().ToLowerInvariant();
        DisplayName = displayName;
        Role = role;
        ApprovalLimit = approvalLimit;
    }

    public Guid Id { get; private set; }
    public string Email { get; private set; } = "";
    public string DisplayName { get; private set; } = "";
    public string Role { get; private set; } = "";
    public decimal ApprovalLimit { get; private set; }
    public string PasswordHash { get; private set; } = "";

    public void SetPasswordHash(string hash) => PasswordHash = hash;
}
