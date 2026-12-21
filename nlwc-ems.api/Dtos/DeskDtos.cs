using System.ComponentModel.DataAnnotations;

namespace nlwc.ems.Dtos;

/// <summary>A whole party registered by staff at the on-site desk, in one transaction: the adult who is present (registering
/// themself, their children, or both), new or existing children, the family's emergency contacts, and the consents the adult gave.</summary>
public class DeskRegistrationRequest
{
    [Required]
    public Guid? EditionId { get; set; }

    [Required]
    public DeskContactRequest? Contact { get; set; }

    /// <summary>Set when the adult is attending too. Null registers only the children.</summary>
    public DeskSelfRequest? Self { get; set; }

    [MaxLength(10)]
    public List<DeskChildRequest> Children { get; set; } = [];

    /// <summary>Added to the family's list. Existing ones are kept.</summary>
    [MaxLength(5)]
    public List<EmergencyContactRequest> EmergencyContacts { get; set; } = [];

    /// <summary>How the adult gave the consents (terms, and for children guardian authorisation and medical emergency).</summary>
    [Required]
    public ConsentCapture? ConsentCapture { get; set; }

    /// <summary>Staff confirm the adult agreed to the required consents. Must be true.</summary>
    public bool ConsentsGiven { get; set; }
}

/// <summary>Either an existing person (<see cref="PersonId"/>) or the details of a new one, who gets no sign-in account.</summary>
public class DeskContactRequest
{
    public Guid? PersonId { get; set; }

    [MaxLength(100)]
    public string? GivenName { get; set; }

    [MaxLength(100)]
    public string? FamilyName { get; set; }

    [MaxLength(100)]
    public string? MiddleName { get; set; }

    /// <summary>Optional when the adult only registers children. Needed when they register themself (for a new person, or an existing
    /// one who has none yet). When given, they must be 18 or over.</summary>
    public DateOnly? DateOfBirth { get; set; }

    public Gender? Gender { get; set; }

    /// <summary>Optional, new people only. Kept as an unverified contact and used for the confirmation email.</summary>
    [EmailAddress, MaxLength(254)]
    public string? Email { get; set; }

    /// <summary>Optional, new people only.</summary>
    [MaxLength(30)]
    public string? Phone { get; set; }
}

public class DeskSelfRequest
{
    [Required]
    public ParticipationMode? ParticipationMode { get; set; }

    /// <summary>Required for day and camp attendance.</summary>
    public HealthRequest? Health { get; set; }
}

/// <summary>Either one of the adult's existing dependants (<see cref="PersonId"/>) or a new child.</summary>
public class DeskChildRequest
{
    public Guid? PersonId { get; set; }

    [MaxLength(100)]
    public string? GivenName { get; set; }

    [MaxLength(100)]
    public string? FamilyName { get; set; }

    public DateOnly? DateOfBirth { get; set; }

    public Gender? Gender { get; set; }

    /// <summary>Required for a new child.</summary>
    public GuardianRelationship? Relationship { get; set; }

    [Required]
    public ParticipationMode? ParticipationMode { get; set; }

    /// <summary>Required for day and camp attendance.</summary>
    public HealthRequest? Health { get; set; }

    /// <summary>Null leaves media permission unanswered (the pass is held until it is answered).</summary>
    public bool? MediaConsent { get; set; }

    [MaxLength(5)]
    public List<AddCollectorRequest> Collectors { get; set; } = [];
}

public class DeskRegistrationResultDto
{
    public Guid ContactPersonId { get; set; }
    public List<DeskRegisteredDto> Registrations { get; set; } = [];

    /// <summary>What happened to the confirmation email, or null when none applies (no children, or no email address).</summary>
    public string? EmailMessage { get; set; }
}

public class DeskRegisteredDto
{
    public Guid RegistrationId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public Guid PersonId { get; set; }
    public string Name { get; set; } = string.Empty;
    public ParticipationMode ParticipationMode { get; set; }
    public RegistrationState State { get; set; }

    /// <summary>True while media permission is unanswered, so the pass is held.</summary>
    public bool HoldsPass { get; set; }

    /// <summary>True for a camper: a camp place given at the desk is approved at once, with no camp review.</summary>
    public bool CampApproved { get; set; }
}

/// <summary>What the desk needs to know about an adult before registering their party for an edition.</summary>
public class DeskFamilyDto
{
    public Guid PersonId { get; set; }
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public DateOnly? DateOfBirth { get; set; }
    public bool HasEmail { get; set; }

    /// <summary>The adult's own live registration for the edition, if any.</summary>
    public string? Reference { get; set; }

    public List<DeskDependantDto> Dependants { get; set; } = [];
    public List<StaffEmergencyContactDto> EmergencyContacts { get; set; } = [];
}

public class DeskDependantDto
{
    public Guid PersonId { get; set; }
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public DateOnly? DateOfBirth { get; set; }
    public Gender? Gender { get; set; }
    public string Relationship { get; set; } = string.Empty;

    /// <summary>The child's live registration for the edition, if any.</summary>
    public string? Reference { get; set; }
}
