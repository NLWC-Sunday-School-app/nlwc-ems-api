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

public class EmailTestRequest
{
    [Required, EmailAddress, MaxLength(254)]
    public string To { get; set; } = string.Empty;
}

public class EmailTestDto
{
    /// <summary>False when Mailgun's domain or API key is missing, so nothing could be sent.</summary>
    public bool Configured { get; set; }
    public bool Sent { get; set; }
    public string To { get; set; } = string.Empty;
    public string? From { get; set; }
}
