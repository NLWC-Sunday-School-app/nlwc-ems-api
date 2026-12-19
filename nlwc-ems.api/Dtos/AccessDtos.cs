using System.ComponentModel.DataAnnotations;

namespace nlwc.ems.Dtos;

public class GrantRoleRequest
{
    [Required]
    public Guid? AccountId { get; set; }

    /// <summary>The role's key, e.g. <c>event_admin</c>.</summary>
    [Required, MaxLength(60)]
    public string Role { get; set; } = string.Empty;

    /// <summary>Null = church-wide.</summary>
    public Guid? EditionId { get; set; }

    [Required, MaxLength(500)]
    public string Reason { get; set; } = string.Empty;

    public DateTime? ExpiresAt { get; set; }
}

public class ReasonRequest
{
    [Required, MaxLength(500)]
    public string Reason { get; set; } = string.Empty;
}

public class PermissionDto
{
    public string Code { get; set; } = string.Empty;

    /// <summary>Null for a church-wide grant.</summary>
    public Guid? EditionId { get; set; }
}

public class AccessMeDto
{
    public bool MfaVerified { get; set; }
    public IReadOnlyList<PermissionDto> Permissions { get; set; } = [];
}

public class StaffLookupDto
{
    public Guid AccountId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
}

/// <summary>A sign-in account as the staff list shows it. No password or MFA secret, only whether one is set.</summary>
public class StaffAccountDto
{
    public Guid AccountId { get; set; }
    public Guid PersonId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;

    /// <summary>Inactive means disabled.</summary>
    public BaseStatus Status { get; set; }

    public bool Locked { get; set; }
    public DateTime? LockedUntil { get; set; }
    public bool HasPassword { get; set; }
    public bool HasGoogle { get; set; }
    public bool EmailVerified { get; set; }
    public bool MfaEnabled { get; set; }
    public DateTime DateCreated { get; set; }
    public DateTime? LastSeenAt { get; set; }

    /// <summary>Names of the roles held through active grants, church-wide or for any edition.</summary>
    public IReadOnlyList<string> Roles { get; set; } = [];
}

/// <summary>One account in full: the list row plus profile, contacts, every grant and recent sessions. No secrets.</summary>
public class StaffAccountDetailDto
{
    public StaffAccountDto Account { get; set; } = new();
    public string? MiddleName { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public Gender? Gender { get; set; }
    public string? MaritalStatus { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public int FailedLogins { get; set; }
    public DateTime? MfaConfirmedAt { get; set; }
    public List<StaffAccountContactDto> Contacts { get; set; } = [];

    /// <summary>Newest first, including revoked and expired grants.</summary>
    public List<StaffAccountGrantDto> Grants { get; set; } = [];

    /// <summary>The ten most recently used sessions.</summary>
    public List<StaffAccountSessionDto> Sessions { get; set; } = [];
}

public class StaffAccountContactDto { public ContactKind Kind { get; set; } public string Value { get; set; } = string.Empty; public DateTime? VerifiedAt { get; set; } }

public class StaffAccountGrantDto
{
    public Guid Id { get; set; }
    public string Role { get; set; } = string.Empty;

    /// <summary>Null for a church-wide grant.</summary>
    public string? EditionName { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? GrantedByEmail { get; set; }
    public DateTime GrantedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

public class StaffAccountSessionDto
{
    public Surface Surface { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime LastSeenAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public bool Active { get; set; }
    public bool MfaVerified { get; set; }
}

public class EmailTestRequest
{
    [Required, EmailAddress, MaxLength(254)]
    public string To { get; set; } = string.Empty;
}

public class EmailTestDto
{
    /// <summary>False when the SendGrid API key or sender is missing, so nothing could be sent.</summary>
    public bool Configured { get; set; }
    public bool Sent { get; set; }
    public string To { get; set; } = string.Empty;
    public string? From { get; set; }
}
