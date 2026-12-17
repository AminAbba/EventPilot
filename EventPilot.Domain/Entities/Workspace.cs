namespace EventPilot.Domain.Entities;

// An organization's private space: its team, its events, and later its plan and billing.
public class Workspace
{
    public Guid Id { get; set; }
    public string Name { get; set; } = default!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }

    public ICollection<WorkspaceMember> Members { get; set; } = new List<WorkspaceMember>();
}

// Lower values have more authority. Every workspace has exactly one Owner.
public enum WorkspaceRole
{
    Owner = 0,
    Admin = 1,
    Organizer = 2,
    Viewer = 3
}

public class WorkspaceMember
{
    public Guid WorkspaceId { get; set; }
    public int UserId { get; set; }
    public WorkspaceRole Role { get; set; }
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;

    public Workspace Workspace { get; set; } = default!;
}

// Only a SHA-256 hash of the emailed token is stored. Pending means neither accepted nor revoked;
// an expired pending invitation can be resent, which issues a new token and expiry.
public class WorkspaceInvitation
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Email { get; set; } = default!;
    public string NormalizedEmail { get; set; } = default!;
    public WorkspaceRole Role { get; set; }
    public byte[] TokenHash { get; set; } = default!;
    public int InvitedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? AcceptedAt { get; set; }
    public int? AcceptedByUserId { get; set; }
    public DateTime? RevokedAt { get; set; }

    public Workspace Workspace { get; set; } = default!;
}
