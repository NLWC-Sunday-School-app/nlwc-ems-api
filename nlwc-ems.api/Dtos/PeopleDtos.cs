using System.ComponentModel.DataAnnotations;

namespace nlwc.ems.Dtos;

public class UpdateProfileRequest
{
    [Required, MaxLength(100)]
    public string GivenName { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string FamilyName { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? MiddleName { get; set; }

    public Gender? Gender { get; set; }

    [MaxLength(30)]
    public string? MaritalStatus { get; set; }

    [MaxLength(60)]
    public string? Country { get; set; }

    [MaxLength(100)]
    public string? City { get; set; }

    /// <summary>Settable once. A later change is refused and goes to review instead.</summary>
    public DateOnly? DateOfBirth { get; set; }
}

public class EmergencyContactDto
{
    public Guid Id { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Relationship { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
}

public class ProfileDto
{
    public Guid PersonId { get; set; }
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public string? MiddleName { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public Gender? Gender { get; set; }
    public string? MaritalStatus { get; set; }
    public string? Country { get; set; }
    public string? City { get; set; }
    public string Email { get; set; } = string.Empty;
    public bool EmailVerified { get; set; }

    /// <summary>True until a date of birth is set; registration is refused until then.</summary>
    public bool NeedsDateOfBirth { get; set; }
}

public class AddDependantRequest
{
    [Required, MaxLength(100)]
    public string GivenName { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string FamilyName { get; set; } = string.Empty;

    [Required]
    public DateOnly? DateOfBirth { get; set; }

    /// <summary>Every child has one: camp rooms, groups and the dashboard counts depend on it.</summary>
    [Required(ErrorMessage = "Select male or female for the child.")]
    public Gender? Gender { get; set; }

    [Required]
    public GuardianRelationship? Relationship { get; set; }
}

public class UpdateDependantRequest
{
    [Required, MaxLength(100)]
    public string GivenName { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string FamilyName { get; set; } = string.Empty;

    /// <summary>Only accepted while the child has none, or when it matches the stored one.</summary>
    public DateOnly? DateOfBirth { get; set; }

    [Required(ErrorMessage = "Select male or female for the child.")]
    public Gender? Gender { get; set; }

    [Required]
    public GuardianRelationship? Relationship { get; set; }
}

public class DependantDto
{
    public Guid PersonId { get; set; }
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public DateOnly? DateOfBirth { get; set; }
    public Gender? Gender { get; set; }
    public string Relationship { get; set; } = string.Empty;
}

public class AddCollectorRequest
{
    [Required, MaxLength(100)]
    public string FullName { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string Relationship { get; set; } = string.Empty;

    [Required]
    public string Phone { get; set; } = string.Empty;

    /// <summary>Null = valid on every event day; otherwise only on these days.</summary>
    public List<DateOnly>? ValidDays { get; set; }
}

public class CollectorDto
{
    public Guid CollectorId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Relationship { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public List<DateOnly>? ValidDays { get; set; }
}

public class EmergencyContactRequest
{
    [Required, MaxLength(100)]
    public string FullName { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string Relationship { get; set; } = string.Empty;

    [Required]
    public string Phone { get; set; } = string.Empty;
}

// ---- Staff: people, duplicates, spouses ----
public class StaffPersonSummaryDto
{
    public Guid Id { get; set; }
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public DateOnly? DateOfBirth { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public int Registrations { get; set; }
}

public class StaffPersonDetailDto
{
    public StaffPersonSummaryDto Person { get; set; } = new();
    public Gender? Gender { get; set; }
    public string? MiddleName { get; set; }

    /// <summary>The sign-in email when the person has an account, otherwise the email they gave (for example at the desk).</summary>
    public string? Email { get; set; }
    public bool EmailVerified { get; set; }
    public string? Phone { get; set; }

    /// <summary>True when the person can sign in: their email is then their sign-in name.</summary>
    public bool HasAccount { get; set; }

    /// <summary>True when the person holds a staff role now. Only a Super Admin may change such a person's sign-in email.</summary>
    public bool IsStaff { get; set; }
    public List<StaffPersonRelationDto> Relations { get; set; } = [];
    public List<StaffPersonRegistrationDto> Registrations { get; set; } = [];

    /// <summary>Set when this record was merged into another one; the record itself is then empty and inactive.</summary>
    public StaffPersonRelationDto? MergedInto { get; set; }
}

public class StaffPersonRelationDto { public string Relation { get; set; } = string.Empty; public Guid PersonId { get; set; } public string Name { get; set; } = string.Empty; }

public class StaffPersonRegistrationDto
{
    public Guid Id { get; set; }
    public string Reference { get; set; } = string.Empty;
    public string EditionName { get; set; } = string.Empty;
    public RegistrationState State { get; set; }
    public ParticipationMode Mode { get; set; }
}

public class DuplicatePairDto { public StaffPersonSummaryDto A { get; set; } = new(); public StaffPersonSummaryDto B { get; set; } = new(); }

public class DismissDuplicateRequest
{
    [Required] public Guid? PersonAId { get; set; }
    [Required] public Guid? PersonBId { get; set; }
    [Required, MaxLength(500)] public string Reason { get; set; } = string.Empty;
}

public class MergePeopleRequest
{
    /// <summary>The record that stays.</summary>
    [Required] public Guid? SurvivorPersonId { get; set; }

    /// <summary>The record whose registrations, family links and sign-in move to the survivor. It is kept, inactive, as a pointer.</summary>
    [Required] public Guid? MergedPersonId { get; set; }

    [Required, MaxLength(500)] public string Reason { get; set; } = string.Empty;
}

public class MergePeopleResultDto
{
    public Guid SurvivorPersonId { get; set; }

    /// <summary>Rows moved onto the survivor, per table.</summary>
    public Dictionary<string, int> Moved { get; set; } = [];
}

public class PairSpouseRequest
{
    [Required] public Guid? SpousePersonId { get; set; }
    [Required, MaxLength(500)] public string Reason { get; set; } = string.Empty;
}

/// <summary>Staff correcting someone's profile. Every field is sent as it should end up; a blank email or phone removes it (an account
/// always keeps an email, since it is the sign-in name).</summary>
public class StaffUpdatePersonRequest
{
    [Required, MaxLength(100)] public string GivenName { get; set; } = string.Empty;
    [MaxLength(100)] public string? MiddleName { get; set; }
    [Required, MaxLength(100)] public string FamilyName { get; set; } = string.Empty;
    public DateOnly? DateOfBirth { get; set; }
    public Gender? Gender { get; set; }
    /// <summary>Checked in the service, so a blank (remove it) is not refused as a malformed address.</summary>
    [MaxLength(254)] public string? Email { get; set; }
    [MaxLength(30)] public string? Phone { get; set; }
    [Required, MaxLength(500)] public string Reason { get; set; } = string.Empty;
}

public class StaffUpdatePersonResultDto
{
    /// <summary>What happened to the sign-in email notices, or null when the sign-in email did not change.</summary>
    public string? EmailMessage { get; set; }
}
