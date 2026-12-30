namespace PayProof.Domain.Platform;

/// <summary>Append-only history. A database trigger blocks UPDATE and DELETE on this table.</summary>
public sealed class AuditEntry
{
    private AuditEntry() { } // EF Core

    public AuditEntry(string actor, string action, string entityType, string entityId, string detail, DateTime now)
    {
        Actor = actor;
        Action = action;
        EntityType = entityType;
        EntityId = entityId;
        Detail = detail;
        At = now;
    }

    public long Id { get; private set; }
    public string Actor { get; private set; } = "";
    public string Action { get; private set; } = "";
    public string EntityType { get; private set; } = "";
    public string EntityId { get; private set; } = "";
    public string Detail { get; private set; } = "";
    public DateTime At { get; private set; }
}
