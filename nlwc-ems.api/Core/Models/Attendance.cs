namespace nlwc.ems.Core.Models;

/// <summary>
/// The custody of one child for one stretch of time: who brought them and when, and who took them away, how that adult was
/// checked and by whom. Not mapped itself; <see cref="DayAttendance"/> and <see cref="CampStay"/> each have their own table.
/// Changes are recorded in the audit chain, with the values they replaced.
/// </summary>
public abstract class CustodyRecord : BaseEntity
{
    public Guid EditionId { get; set; }
    public Guid RegistrationId { get; set; }
    public Guid PersonId { get; set; }

    public DateTime CheckedInAt { get; set; }

    /// <summary>The staff member's person id.</summary>
    public Guid CheckedInBy { get; set; }

    /// <summary>The adult who brought the child, as they gave their name. Optional.</summary>
    public string? BroughtBy { get; set; }

    public DateTime? CheckedOutAt { get; set; }
    public Guid? CheckedOutBy { get; set; }
    public CollectorSource? CollectorSource { get; set; }

    /// <summary>The guardian's person id, the pick-up person's or the collector's id. Null for an unlisted adult.</summary>
    public Guid? CollectorSourceId { get; set; }

    /// <summary>Copied at checkout, so a later edit of the list cannot rewrite who took the child.</summary>
    public string? CollectorName { get; set; }

    public string? CollectorRelationship { get; set; }

    /// <summary>The officer confirmed they checked the adult's identity. A checkout is refused without it.</summary>
    public bool IdentityVerified { get; set; }

    /// <summary>For an unlisted adult: the supervisor who released the child, and why.</summary>
    public Guid? ReleaseApprovedBy { get; set; }

    public string? ReleaseReason { get; set; }
}

/// <summary>A walk-in child's attendance on one event day. One row per registration per day: Monday's checkout does not touch Tuesday.</summary>
public class DayAttendance : CustodyRecord
{
    public DateOnly Day { get; set; }
}

/// <summary>A camper's stay: arrival once, final departure once. One row per registration.</summary>
public class CampStay : CustodyRecord;
