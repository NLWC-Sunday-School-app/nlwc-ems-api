using System.ComponentModel.DataAnnotations;

namespace nlwc.ems.Dtos;

/// <summary>The check-in roster for one day. Walk-in children carry that day's record; campers carry their stay.</summary>
public class CheckinRosterDto
{
    public DateOnly Day { get; set; }

    /// <summary>Today in the edition's timezone. Check-in only happens today.</summary>
    public DateOnly Today { get; set; }

    public bool IsEventDay { get; set; }
    public List<DateOnly> Days { get; set; } = [];
    public List<CheckinRowDto> Rows { get; set; } = [];
}

/// <summary>The minimum a gate needs: no date of birth, health detail, address or payment.</summary>
public class CheckinRowDto
{
    public Guid RegistrationId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public Guid PersonId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int? Age { get; set; }
    public ParticipationMode ParticipationMode { get; set; }
    public CustodyStatus Status { get; set; }
    public DateTime? CheckedInAt { get; set; }
    public DateTime? CheckedOutAt { get; set; }
    public string? CollectedBy { get; set; }

    /// <summary>True when the family disclosed a health or welfare need. The detail is not shown here.</summary>
    public bool HasHealthFlags { get; set; }

    /// <summary>Why this child cannot be checked in (e.g. a camp request that was not approved). Null when they can.</summary>
    public string? Blocked { get; set; }
}

/// <summary>One child at the gate: the row, who brought them, and the adults who may collect them that day.</summary>
public class CheckinChildDto
{
    public CheckinRowDto Child { get; set; } = new();
    public DateOnly Day { get; set; }
    public string? BroughtBy { get; set; }
    public string? CheckedInByName { get; set; }
    public string? CheckedOutByName { get; set; }
    public string? CollectorRelationship { get; set; }
    public CollectorSource? CollectorSource { get; set; }
    public string? ReleaseReason { get; set; }
    public List<AllowedCollectorDto> Collectors { get; set; } = [];
}

public class AllowedCollectorDto
{
    public CollectorSource Source { get; set; }

    /// <summary>The guardian's person id, the pick-up person's or the collector's id. Send it back with the source to check out.</summary>
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;
    public string Relationship { get; set; } = string.Empty;
    public string? Phone { get; set; }
}

public class CheckInRequest
{
    /// <summary>The adult who brought the child, as they give their name.</summary>
    [MaxLength(200)]
    public string? BroughtBy { get; set; }
}

/// <summary>Releases a child. Either a listed adult (<see cref="Source"/> Guardian, PickupPerson or Collector with <see cref="SourceId"/>)
/// or, for a supervisor only, an adult on no list (<see cref="Source"/> Unlisted with their name, relationship and a reason).</summary>
public class CheckOutRequest
{
    [Required]
    public CollectorSource? Source { get; set; }

    public Guid? SourceId { get; set; }

    /// <summary>The officer checked the adult's identity. Must be true.</summary>
    public bool IdentityVerified { get; set; }

    [MaxLength(200)]
    public string? UnlistedName { get; set; }

    [MaxLength(100)]
    public string? UnlistedRelationship { get; set; }

    [MaxLength(500)]
    public string? Reason { get; set; }

    /// <summary>A walk-in child's earlier day that was never closed. Defaults to today; never a future day.</summary>
    public DateOnly? Day { get; set; }
}

/// <summary>A supervisor undoes the latest step: a checkout if there is one, otherwise the check-in.</summary>
public class ReverseCustodyRequest
{
    [Required, MaxLength(500)]
    public string Reason { get; set; } = string.Empty;

    /// <summary>The walk-in day to correct. Defaults to today.</summary>
    public DateOnly? Day { get; set; }
}

public class CustodyActionResultDto
{
    public CheckinRowDto Child { get; set; } = new();

    /// <summary>What happened to the parent's email, for the officer.</summary>
    public string? EmailMessage { get; set; }
}

/// <summary>Check-in over the whole event, for the dashboard: one anonymous row per walk-in day or camp stay.</summary>
public class CheckinTrendsDto
{
    public DateOnly Today { get; set; }
    public List<DateOnly> Days { get; set; } = [];
    public List<CheckinTrendRow> Rows { get; set; } = [];

    /// <summary>Every approved camper, arrived or not, without names: the dashboard's camp rooms.</summary>
    public List<CamperPlaceRow> Campers { get; set; } = [];
}

public class CamperPlaceRow
{
    public Gender? Gender { get; set; }
    public int? Age { get; set; }
    /// <summary>Their camp room (1–4, by age); null when the age is not known.</summary>
    public int? Room { get; set; }
    /// <summary>The local day they arrived at camp; null while not arrived.</summary>
    public DateOnly? ArrivedOn { get; set; }
    /// <summary>The local day they left camp; null while not left.</summary>
    public DateOnly? LeftOn { get; set; }
}

public class CheckinTrendRow
{
    /// <summary>Day (walk-in) or Camp.</summary>
    public ParticipationMode Mode { get; set; }
    /// <summary>The walk-in day, or the local day the camper arrived.</summary>
    public DateOnly Day { get; set; }
    /// <summary>The local day they were collected or left camp; null while still on site.</summary>
    public DateOnly? LeftOn { get; set; }
    /// <summary>A walk-in from an earlier day never checked out.</summary>
    public bool LatePickup { get; set; }
    public Gender? Gender { get; set; }
    public int? Age { get; set; }
    public string? AgeBand { get; set; }
}

public class CheckinSummaryDto
{
    public DateOnly Day { get; set; }
    public DateOnly Today { get; set; }
    public WalkInCounts WalkIn { get; set; } = new();
    public CampCounts Camp { get; set; } = new();

    /// <summary>Children not yet collected: walk-ins checked in that day, then campers on site. Late pick-ups first.</summary>
    public List<CheckinRowDto> OnSite { get; set; } = [];
}

public class WalkInCounts
{
    public int Expected { get; set; }
    public int NotArrived { get; set; }
    public int OnSite { get; set; }
    public int CheckedOut { get; set; }
    public int LatePickup { get; set; }
}

public class CampCounts
{
    public int Expected { get; set; }
    public int NotArrived { get; set; }
    public int OnSite { get; set; }
    public int Departed { get; set; }
}

/// <summary>One camp room's approved campers, for the dashboard's room list.</summary>
public class CampRoomListDto
{
    public Gender Gender { get; set; }
    public int Room { get; set; }
    public string RoomLabel { get; set; } = string.Empty;
    /// <summary>The day whose end the statuses describe; null for now.</summary>
    public DateOnly? At { get; set; }
    public DateOnly Today { get; set; }
    public List<CampRoomOccupantDto> Rows { get; set; } = [];
}

public class CampRoomOccupantDto
{
    public Guid RegistrationId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Reference { get; set; } = string.Empty;
    public int? Age { get; set; }
    /// <summary>InRoom, NotArrived or Left.</summary>
    public string Status { get; set; } = string.Empty;
    public DateTime? CheckedInAt { get; set; }
    public DateTime? CheckedOutAt { get; set; }
    public string? ParentName { get; set; }
    /// <summary>Only for staff who may see health flags.</summary>
    public bool? HasHealthFlags { get; set; }
}
