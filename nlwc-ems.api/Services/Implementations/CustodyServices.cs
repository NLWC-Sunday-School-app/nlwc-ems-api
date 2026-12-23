using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using nlwc.ems.Core.Models;
using nlwc.ems.Dtos;
using nlwc.ems.Services.Messaging;
using nlwc.ems.Services.Options;

namespace nlwc.ems.Services.Implementations;

/// <summary>The rules of child check-in, kept free of storage so they can be read and tested on their own.</summary>
public static class CustodyRules
{
    /// <summary>Walk-in children up to this age (on the edition's reference date) are checked in and out. Older walk-ins come and go on
    /// their own.</summary>
    public const int MaxAge = 16;

    /// <summary>Every camper who is a child (under 18 on the reference date) is checked in and out, including the 17-year-olds the camp
    /// age allowance lets in: a camper stays overnight, so the church must know who is on site.</summary>
    public const int MaxCampAge = RegistrationRules.AdultAge - 1;

    /// <summary>The camp's rooms, the same four on the male and the female side, by age on the reference date. Room 1 takes anyone 11 or
    /// under (the age allowance lets in 9-year-olds) and room 4 anyone 16 or over.</summary>
    public static readonly (int Room, int MinAge, int MaxAge, string Label)[] CampRooms =
        [(1, 0, 11, "11 and under"), (2, 12, 13, "12 to 13"), (3, 14, 15, "14 to 15"), (4, 16, 99, "16 and over")];

    /// <summary>The room for a camper of this age, or null when the age is not known.</summary>
    public static int? CampRoom(int? age) => age is { } a ? CampRooms.First(r => a >= r.MinAge && a <= r.MaxAge || r.Room == 4 && a > r.MaxAge).Room : null;

    /// <summary>When walk-in children are due to be collected if the edition sets no pick-up window (NLWC's announced 4–6pm).</summary>
    public static readonly TimeOnly DefaultPickupEnd = new(18, 0);

    public static DateTime LocalNow(EventEdition edition, DateTime utcNow) => TimeZoneInfo.ConvertTimeFromUtc(utcNow, Zone(edition));

    public static DateTime ToLocal(EventEdition edition, DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone(edition));

    private static TimeZoneInfo Zone(EventEdition edition)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(edition.Timezone); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.CreateCustomTimeZone("WAT", TimeSpan.FromHours(1), "WAT", "WAT"); }
    }

    /// <summary>Why a child on the roster cannot be checked in, or null. A walk-in registration must be confirmed; a camp request
    /// must have been approved.</summary>
    public static string? Blocked(CustodyRosterRow row) => row.ParticipationMode switch
    {
        ParticipationMode.Camp when row.CampDecision != CampDecisionKind.Approved =>
            row.CampDecision switch
            {
                CampDecisionKind.Waitlisted => "On the camp waitlist. Send the family to the desk.",
                CampDecisionKind.Declined => "Camp place declined. Send the family to the desk.",
                _ => "Camp request not reviewed yet. Send the family to the desk."
            },
        ParticipationMode.Day when row.State is not (RegistrationState.Confirmed or RegistrationState.Completed) =>
            "Registration is not confirmed. Send the family to the desk.",
        _ => null
    };

    /// <summary>A walk-in child still checked in after the pick-up window of their day (or on a past day) is a late pick-up.
    /// Campers are never late: they are meant to stay.</summary>
    public static CustodyStatus Status(CustodyRosterRow row, DateOnly day, DateTime localNow, TimeOnly? pickupEnd)
    {
        if (row.CheckedInAt is null) return CustodyStatus.NotArrived;
        if (row.CheckedOutAt is not null) return CustodyStatus.CheckedOut;
        if (row.ParticipationMode == ParticipationMode.Day)
        {
            var today = DateOnly.FromDateTime(localNow);
            if (day < today || (day == today && TimeOnly.FromDateTime(localNow) > (pickupEnd ?? DefaultPickupEnd))) return CustodyStatus.LatePickup;
        }
        return CustodyStatus.CheckedIn;
    }
}

public class CustodyService(IUnitOfWork unitOfWork, ICustodyDao custodyDao, IRegistrationDao registrationDao, IEditionDao editionDao,
    IPersonDao personDao, IAccountDao accountDao, IVerifiedContactDao contactDao, IGuardianAuthorizationDao guardianDao,
    IEmergencyContactDao emergencyContactDao, IAuthorizedCollectorDao collectorDao, IAccessLogDao accessLogDao, IFieldEncryptor encryptor,
    IAuditEventPublisher auditPublisher, IEmailService email, IOptions<EmailOptions> mailOptions, TimeProvider clock,
    ILogger<CustodyService> logger) : ICustodyService
{
    public async Task<Guid> GetEditionIdAsync(Guid registrationId)
        => (await registrationDao.RetrieveByIdAsync(registrationId) ?? throw new NotFoundException("Not found.")).EditionId;

    public async Task<CheckinRosterDto> GetRosterAsync(Guid editionId, DateOnly? day, string? text)
    {
        var edition = await EnabledEditionAsync(editionId);
        var localNow = CustodyRules.LocalNow(edition, clock.GetUtcNow().UtcDateTime);
        var today = DateOnly.FromDateTime(localNow);
        var on = day ?? today;
        var rows = await custodyDao.RetrieveRosterAsync(edition.Id, on, CustodyRules.MaxAge, CustodyRules.MaxCampAge, text);
        return new CheckinRosterDto
        {
            Day = on, Today = today, IsEventDay = IsEventDay(edition, on), Days = edition.Days.Select(d => d.Day).OrderBy(d => d).ToList(),
            Rows = rows.Select(r => ToRow(r, on, localNow, edition)).ToList()
        };
    }

    public async Task<CheckinChildDto> GetChildAsync(Guid actorAccountId, Guid registrationId, DateOnly? day)
    {
        var (edition, row, localNow) = await LoadAsync(registrationId, day);
        var on = day ?? DateOnly.FromDateTime(localNow);

        // The collector list carries phone numbers: logged before it leaves.
        await accessLogDao.InsertAsync(new AccessLog
        {
            Id = Guid.NewGuid(), ActorAccountId = actorAccountId, Resource = "collectors", SubjectPersonId = row.PersonId, EditionId = edition.Id,
            Reason = "Child check-in"
        });

        CustodyRecord? record = row.ParticipationMode == ParticipationMode.Camp
            ? await custodyDao.RetrieveStayAsync(registrationId)
            : await custodyDao.RetrieveDayAsync(registrationId, on);
        return new CheckinChildDto
        {
            Child = ToRow(row, on, localNow, edition), Day = on,
            BroughtBy = record?.BroughtBy, CollectorRelationship = record?.CollectorRelationship, CollectorSource = record?.CollectorSource,
            ReleaseReason = record?.ReleaseReason,
            CheckedInByName = record is null ? null : await NameOfAsync(record.CheckedInBy),
            CheckedOutByName = record?.CheckedOutBy is { } outBy ? await NameOfAsync(outBy) : null,
            Collectors = await AllowedCollectorsAsync(row.PersonId, on, withPhones: true)
        };
    }

    public async Task<CustodyActionResultDto> CheckInAsync(Guid staffPersonId, Guid registrationId, CheckInRequest request)
    {
        var (edition, row, localNow) = await LoadAsync(registrationId, null);
        var today = DateOnly.FromDateTime(localNow);
        var name = FullName(row);
        if (CustodyRules.Blocked(row) is { } blocked) throw new AppException($"{name} cannot be checked in. {blocked}", isConflict: true, code: "not_checkable");
        if (!IsEventDay(edition, today))
            throw new AppException($"Today is not an event day for {edition.Name}.", isConflict: true, code: "not_event_day");

        var camp = row.ParticipationMode == ParticipationMode.Camp;
        var broughtBy = string.IsNullOrWhiteSpace(request.BroughtBy) ? null : request.BroughtBy.Trim();
        var now = clock.GetUtcNow().UtcDateTime;

        await unitOfWork.RunAsync(async () =>
        {
            bool inserted;
            if (camp)
                inserted = await custodyDao.TryInsertStayAsync(new CampStay
                {
                    Id = Guid.NewGuid(), EditionId = edition.Id, RegistrationId = registrationId, PersonId = row.PersonId, CheckedInAt = now, CheckedInBy = staffPersonId, BroughtBy = broughtBy
                });
            else
                inserted = await custodyDao.TryInsertDayAsync(new DayAttendance
                {
                    Id = Guid.NewGuid(), EditionId = edition.Id, RegistrationId = registrationId, PersonId = row.PersonId, Day = today,
                    CheckedInAt = now, CheckedInBy = staffPersonId, BroughtBy = broughtBy
                });
            if (!inserted)
            {
                if (row.CheckedOutAt is not null || (camp ? (await custodyDao.RetrieveStayAsync(registrationId))?.CheckedOutAt : (await custodyDao.RetrieveDayAsync(registrationId, today))?.CheckedOutAt) is not null)
                    throw new AppException(camp ? $"{name} has already left camp. A supervisor can undo the departure."
                        : $"{name} was already checked out today. A supervisor can undo the checkout.", isConflict: true, code: "already_checked_out");
                throw new AppException(camp ? $"{name} has already arrived at camp." : $"{name} is already checked in today.", isConflict: true, code: "already_checked_in");
            }
            await auditPublisher.PublishAsync(new EntityAuditEvent
            {
                EntityType = camp ? nameof(CampStay) : nameof(DayAttendance), RecordId = registrationId.ToString(), DisplayName = $"{name} ({row.Reference})",
                Action = camp ? "custody.camp_arrival" : "custody.day_checkin", EditionId = edition.Id,
                Detail = new { day = camp ? (DateOnly?)null : today, staffPersonId, broughtBy }
            });
            return true;
        });

        var after = await ReloadAsync(edition, registrationId, today);
        var message = await NotifyAsync(edition, after, camp ? CustodyEmailKind.ArrivedAtCamp : CustodyEmailKind.CheckedIn, now, broughtBy, null, null);
        return new CustodyActionResultDto { Child = ToRow(after, today, CustodyRules.LocalNow(edition, clock.GetUtcNow().UtcDateTime), edition), EmailMessage = message };
    }

    public async Task<CustodyActionResultDto> CheckOutAsync(Guid staffPersonId, Guid registrationId, CheckOutRequest request, bool canReleaseUnlisted)
    {
        var (edition, row, localNow) = await LoadAsync(registrationId, null);
        var today = DateOnly.FromDateTime(localNow);
        var name = FullName(row);
        var camp = row.ParticipationMode == ParticipationMode.Camp;
        var day = camp ? today : request.Day ?? today;
        if (day > today) throw new ValidationException(["A child cannot be checked out for a day that has not come yet."], "future_day");

        CustodyRecord? record = camp ? await custodyDao.RetrieveStayAsync(registrationId) : await custodyDao.RetrieveDayAsync(registrationId, day);
        if (record is null)
            throw new AppException(camp ? $"{name} has not arrived at camp." : $"{name} is not checked in {(day == today ? "today" : "that day")}.", isConflict: true, code: "not_checked_in");
        if (record.CheckedOutAt is not null)
            throw new AppException(camp ? $"{name} has already left camp." : $"{name} is already checked out.", isConflict: true, code: "already_checked_out");
        if (!request.IdentityVerified)
            throw new ValidationException(["Check the adult's identity before releasing the child."], "identity_not_verified");

        string collectorName, relationship;
        Guid? sourceId = null, approvedBy = null;
        string? reason = null;
        var source = request.Source!.Value;
        if (source == CollectorSource.Unlisted)
        {
            if (!canReleaseUnlisted)
                throw new AppException($"That adult is not on {row.GivenName}'s list. Only a supervisor can release a child to them.", isConflict: true, code: "supervisor_required");
            if (string.IsNullOrWhiteSpace(request.UnlistedName) || string.IsNullOrWhiteSpace(request.UnlistedRelationship) || string.IsNullOrWhiteSpace(request.Reason))
                throw new ValidationException(["Enter the adult's name, their relationship to the child, and why they may take the child."], "unlisted_details_required");
            collectorName = request.UnlistedName.Trim();
            relationship = request.UnlistedRelationship.Trim();
            reason = request.Reason.Trim();
            approvedBy = staffPersonId;
        }
        else
        {
            var allowed = (await AllowedCollectorsAsync(row.PersonId, day, withPhones: false))
                .FirstOrDefault(c => c.Source == source && c.Id == request.SourceId)
                ?? throw new AppException($"That adult is not on {row.GivenName}'s list for this day. A supervisor must release the child.", isConflict: true, code: "collector_not_allowed");
            collectorName = allowed.Name;
            relationship = allowed.Relationship;
            sourceId = allowed.Id;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        record.CheckedOutAt = now;
        record.CheckedOutBy = staffPersonId;
        record.CollectorSource = source;
        record.CollectorSourceId = sourceId;
        record.CollectorName = collectorName;
        record.CollectorRelationship = relationship;
        record.IdentityVerified = true;
        record.ReleaseApprovedBy = approvedBy;
        record.ReleaseReason = reason;

        await unitOfWork.RunAsync(async () =>
        {
            var done = camp ? await custodyDao.TryCheckOutAsync((CampStay)record) : await custodyDao.TryCheckOutAsync((DayAttendance)record);
            if (!done) throw new AppException(camp ? $"{name} has already left camp." : $"{name} is already checked out.", isConflict: true, code: "already_checked_out");
            await auditPublisher.PublishAsync(new EntityAuditEvent
            {
                EntityType = camp ? nameof(CampStay) : nameof(DayAttendance), RecordId = registrationId.ToString(), DisplayName = $"{name} ({row.Reference})",
                Action = camp ? "custody.camp_departure" : "custody.day_checkout", EditionId = edition.Id, Reason = reason,
                Detail = new
                {
                    day = camp ? (DateOnly?)null : day, staffPersonId, collectorSource = source.ToString(), collectorSourceId = sourceId, collectorName,
                    collectorRelationship = relationship, identityVerified = true, releaseApprovedBy = approvedBy
                }
            });
            return true;
        });

        var after = await ReloadAsync(edition, registrationId, day);
        var message = await NotifyAsync(edition, after, camp ? CustodyEmailKind.LeftCamp : CustodyEmailKind.CheckedOut, now, null, collectorName, relationship);
        return new CustodyActionResultDto { Child = ToRow(after, day, CustodyRules.LocalNow(edition, clock.GetUtcNow().UtcDateTime), edition), EmailMessage = message };
    }

    public async Task<CheckinRowDto> ReverseAsync(Guid staffPersonId, Guid registrationId, ReverseCustodyRequest request)
    {
        var (edition, row, localNow) = await LoadAsync(registrationId, null);
        var today = DateOnly.FromDateTime(localNow);
        var camp = row.ParticipationMode == ParticipationMode.Camp;
        var day = camp ? today : request.Day ?? today;
        var name = FullName(row);
        CustodyRecord record = (camp ? await custodyDao.RetrieveStayAsync(registrationId) : (CustodyRecord?)await custodyDao.RetrieveDayAsync(registrationId, day))
            ?? throw new AppException($"{name} has nothing to undo{(camp ? "" : " for that day")}.", isConflict: true, code: "nothing_to_reverse");
        var undoingCheckout = record.CheckedOutAt is not null;

        await unitOfWork.RunAsync(async () =>
        {
            var done = (camp, undoingCheckout) switch
            {
                (true, true) => await custodyDao.TryUndoCheckOutAsync<CampStay>(record.Id),
                (true, false) => await custodyDao.TryDeleteOpenAsync<CampStay>(record.Id),
                (false, true) => await custodyDao.TryUndoCheckOutAsync<DayAttendance>(record.Id),
                (false, false) => await custodyDao.TryDeleteOpenAsync<DayAttendance>(record.Id)
            };
            if (!done) throw new AppException($"{name}'s record changed while you were looking. Check it again.", isConflict: true, code: "record_changed");
            await auditPublisher.PublishAsync(new EntityAuditEvent
            {
                EntityType = camp ? nameof(CampStay) : nameof(DayAttendance), RecordId = registrationId.ToString(), DisplayName = $"{name} ({row.Reference})",
                Action = (camp, undoingCheckout) switch
                {
                    (true, true) => "custody.camp_departure_reversed",
                    (true, false) => "custody.camp_arrival_reversed",
                    (false, true) => "custody.day_checkout_reversed",
                    _ => "custody.day_checkin_reversed"
                },
                EditionId = edition.Id, Reason = request.Reason.Trim(),
                // What was removed, so the trail keeps it.
                Detail = new
                {
                    day = camp ? (DateOnly?)null : day, staffPersonId,
                    removed = new
                    {
                        record.CheckedInAt, record.CheckedInBy, record.BroughtBy, record.CheckedOutAt, record.CheckedOutBy,
                        collectorSource = record.CollectorSource?.ToString(), record.CollectorSourceId, record.CollectorName, record.CollectorRelationship,
                        record.ReleaseApprovedBy, record.ReleaseReason
                    }
                }
            });
            return true;
        });

        return ToRow(await ReloadAsync(edition, registrationId, day), day, CustodyRules.LocalNow(edition, clock.GetUtcNow().UtcDateTime), edition);
    }

    public async Task<CheckinSummaryDto> GetSummaryAsync(Guid editionId, DateOnly? day)
    {
        var roster = await GetRosterAsync(editionId, day, null);
        var walkIn = roster.Rows.Where(r => r.ParticipationMode == ParticipationMode.Day && r.Blocked is null).ToList();
        var campers = roster.Rows.Where(r => r.ParticipationMode == ParticipationMode.Camp && r.Blocked is null).ToList();
        return new CheckinSummaryDto
        {
            Day = roster.Day, Today = roster.Today,
            WalkIn = new WalkInCounts
            {
                Expected = walkIn.Count,
                NotArrived = walkIn.Count(r => r.Status == CustodyStatus.NotArrived),
                OnSite = walkIn.Count(r => r.Status is CustodyStatus.CheckedIn or CustodyStatus.LatePickup),
                CheckedOut = walkIn.Count(r => r.Status == CustodyStatus.CheckedOut),
                LatePickup = walkIn.Count(r => r.Status == CustodyStatus.LatePickup)
            },
            Camp = new CampCounts
            {
                Expected = campers.Count,
                NotArrived = campers.Count(r => r.Status == CustodyStatus.NotArrived),
                OnSite = campers.Count(r => r.Status == CustodyStatus.CheckedIn),
                Departed = campers.Count(r => r.Status == CustodyStatus.CheckedOut)
            },
            OnSite = walkIn.Concat(campers).Where(r => r.Status is CustodyStatus.CheckedIn or CustodyStatus.LatePickup)
                .OrderBy(r => r.Status == CustodyStatus.LatePickup ? 0 : 1).ThenBy(r => r.ParticipationMode).ThenBy(r => r.Name).ToList()
        };
    }

    public async Task<CheckinTrendsDto> GetTrendsAsync(Guid editionId)
    {
        var edition = await EnabledEditionAsync(editionId);
        var today = DateOnly.FromDateTime(CustodyRules.LocalNow(edition, clock.GetUtcNow().UtcDateTime));
        DateOnly Local(DateTime utc) => DateOnly.FromDateTime(CustodyRules.LocalNow(edition, DateTime.SpecifyKind(utc, DateTimeKind.Utc)));
        var facts = await custodyDao.RetrieveAttendanceFactsAsync(edition.Id);
        var campers = (await custodyDao.RetrieveRosterAsync(edition.Id, today, CustodyRules.MaxAge, CustodyRules.MaxCampAge, null))
            .Where(r => r.ParticipationMode == ParticipationMode.Camp && CustodyRules.Blocked(r) is null)
            .Select(r => new CamperPlaceRow
            {
                Gender = r.Gender, Age = r.AgeOnReferenceDate, Room = CustodyRules.CampRoom(r.AgeOnReferenceDate),
                ArrivedOn = r.CheckedInAt is { } i ? Local(i) : null, LeftOn = r.CheckedOutAt is { } o ? Local(o) : null
            }).ToList();
        return new CheckinTrendsDto
        {
            Campers = campers,
            Today = today,
            Days = edition.Days.Select(d => d.Day).OrderBy(d => d).ToList(),
            Rows = facts.Select(f =>
            {
                var day = f.Day ?? Local(f.CheckedInAt);
                var leftOn = f.CheckedOutAt is { } o ? (f.Day ?? Local(o)) : (DateOnly?)null;
                return new CheckinTrendRow
                {
                    Mode = f.Mode, Day = day, LeftOn = leftOn, LatePickup = f.Mode == ParticipationMode.Day && leftOn is null && day < today,
                    Gender = f.Gender, Age = f.Age, AgeBand = f.AgeBand
                };
            }).OrderBy(r => r.Day).ToList()
        };
    }

    public async Task<CampRoomListDto> GetRoomAsync(Guid editionId, Gender gender, int room, DateOnly? at, bool includeHealthFlags)
    {
        if (CustodyRules.CampRooms.All(r => r.Room != room)) throw new ValidationException(["There is no such room."], "room_unknown");
        var edition = await EnabledEditionAsync(editionId);
        var localNow = CustodyRules.LocalNow(edition, clock.GetUtcNow().UtcDateTime);
        var today = DateOnly.FromDateTime(localNow);
        var mine = (await custodyDao.RetrieveRosterAsync(edition.Id, today, CustodyRules.MaxAge, CustodyRules.MaxCampAge, null))
            .Where(r => r.ParticipationMode == ParticipationMode.Camp && CustodyRules.Blocked(r) is null && r.Gender == gender
                        && CustodyRules.CampRoom(r.AgeOnReferenceDate) == room)
            .ToList();
        var parents = await custodyDao.RetrieveParentNamesAsync(mine.Select(r => r.RegistrationId).ToList());
        var spec = CustodyRules.CampRooms.Single(r => r.Room == room);
        return new CampRoomListDto
        {
            Gender = gender, Room = room, RoomLabel = spec.Label, At = at, Today = today,
            Rows = mine.Select(r =>
            {
                DateOnly? arrived = r.CheckedInAt is { } i ? DateOnly.FromDateTime(CustodyRules.ToLocal(edition, i)) : null;
                DateOnly? left = r.CheckedOutAt is { } o ? DateOnly.FromDateTime(CustodyRules.ToLocal(edition, o)) : null;
                // Where the camper was at the end of day "at" (or right now).
                var status = at is not { } day
                    ? (arrived is null ? "NotArrived" : left is null ? "InRoom" : "Left")
                    : (arrived is null || arrived > day ? "NotArrived" : left is { } l && l <= day ? "Left" : "InRoom");
                return new CampRoomOccupantDto
                {
                    RegistrationId = r.RegistrationId, Name = FullName(r), Reference = r.Reference, Age = r.AgeOnReferenceDate, Status = status,
                    CheckedInAt = r.CheckedInAt, CheckedOutAt = r.CheckedOutAt, ParentName = parents.GetValueOrDefault(r.RegistrationId),
                    HasHealthFlags = includeHealthFlags ? r.HasHealthFlags : null
                };
            }).OrderBy(x => x.Status == "InRoom" ? 0 : x.Status == "NotArrived" ? 1 : 2).ThenBy(x => x.Name).ToList()
        };
    }

    public async Task<string> ExportRoomAsync(Guid editionId, Gender gender, int room, DateOnly? at, bool inRoomOnly, bool includeHealthFlags, string reason)
    {
        var list = await GetRoomAsync(editionId, gender, room, at, includeHealthFlags);
        var edition = await EnabledEditionAsync(editionId);
        var rows = list.Rows.Where(r => !inRoomOnly || r.Status == "InRoom").ToList();
        string Time(DateTime? utc) => utc is { } t ? CustodyRules.ToLocal(edition, t).ToString("yyyy-MM-dd HH:mm") : "";
        var status = new Dictionary<string, string> { ["InRoom"] = "In room", ["NotArrived"] = "Not arrived", ["Left"] = "Left camp" };
        var sb = new System.Text.StringBuilder();
        sb.Append("Room,Side,Name,Reference,Age,Status,Arrived,Left,Parent or guardian");
        if (includeHealthFlags) sb.Append(",Health flags");
        sb.Append("\r\n");
        var roomName = $"Room {room} ({list.RoomLabel})";
        foreach (var r in rows)
        {
            sb.Append(string.Join(',', CsvText.Cell(roomName), gender, CsvText.Cell(r.Name), CsvText.Cell(r.Reference), r.Age?.ToString() ?? "",
                status[r.Status], Time(r.CheckedInAt), Time(r.CheckedOutAt), CsvText.Cell(r.ParentName ?? "")));
            if (includeHealthFlags) sb.Append(',').Append(r.HasHealthFlags == true ? "Yes" : "No");
            sb.Append("\r\n");
        }
        await auditPublisher.PublishAsync(new EntityAuditEvent
        {
            EntityType = nameof(CampStay), RecordId = editionId.ToString(), DisplayName = $"{gender} {roomName} export",
            Action = "checkin.room_exported", Reason = $"{reason.Trim()} ({rows.Count} rows)", EditionId = editionId,
            Detail = new { gender = gender.ToString(), room, at, inRoomOnly }
        });
        return sb.ToString();
    }

    public async Task<string> ExportOnSiteAsync(Guid editionId, DateOnly? day, ParticipationMode? mode, CustodyStatus? status, string? q, bool includeHealthFlags, string reason)
    {
        var edition = await EnabledEditionAsync(editionId);
        var summary = await GetSummaryAsync(editionId, day);
        var rows = FilterOnSite(summary.OnSite, mode, status, q);
        string Time(DateTime? utc) => utc is { } t ? CustodyRules.ToLocal(edition, t).ToString("yyyy-MM-dd HH:mm") : "";
        string Status(CheckinRowDto r) => r.Status == CustodyStatus.LatePickup ? "Late pick-up" : r.ParticipationMode == ParticipationMode.Camp ? "At camp" : "Checked in";
        var sb = new System.Text.StringBuilder();
        sb.Append("Name,Reference,Type,Age,Status,In since");
        if (includeHealthFlags) sb.Append(",Health flags");
        sb.Append("\r\n");
        foreach (var r in rows)
        {
            sb.Append(string.Join(',', CsvText.Cell(r.Name), CsvText.Cell(r.Reference), r.ParticipationMode == ParticipationMode.Camp ? "Camp" : "Walk-in",
                r.Age?.ToString() ?? "", Status(r), Time(r.CheckedInAt)));
            if (includeHealthFlags) sb.Append(',').Append(r.HasHealthFlags ? "Yes" : "No");
            sb.Append("\r\n");
        }
        await auditPublisher.PublishAsync(new EntityAuditEvent
        {
            EntityType = nameof(DayAttendance), RecordId = editionId.ToString(), DisplayName = $"Not yet collected export ({summary.Day:yyyy-MM-dd})",
            Action = "checkin.onsite_exported", Reason = $"{reason.Trim()} ({rows.Count} rows)", EditionId = editionId,
            Detail = new { day = summary.Day, mode = mode?.ToString(), status = status?.ToString(), q }
        });
        return sb.ToString();
    }

    /// <summary>The console's filters on the on-site list: type, status, and text in the name or reference (case ignored).</summary>
    public static List<CheckinRowDto> FilterOnSite(IEnumerable<CheckinRowDto> rows, ParticipationMode? mode, CustodyStatus? status, string? q)
    {
        var needle = q?.Trim();
        return rows.Where(r => (mode is null || r.ParticipationMode == mode) && (status is null || r.Status == status)
            && (string.IsNullOrEmpty(needle) || r.Name.Contains(needle, StringComparison.OrdinalIgnoreCase) || r.Reference.Contains(needle, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    // ---- helpers ----

    private async Task<EventEdition> EnabledEditionAsync(Guid editionId)
    {
        var edition = await editionDao.RetrieveByIdAsync(editionId) ?? throw new NotFoundException("Edition not found.");
        if (!await editionDao.IsCapabilityEnabledAsync(edition.Id, Capability.DailyCheckin))
            throw new AppException("Child check-in is off for this edition. Turn on daily child check-in/out in the edition's settings.", isConflict: true, code: "checkin_off");
        return edition;
    }

    /// <summary>The child's edition (check-in turned on) and roster row. A person who is not a walk-in or camping child of the
    /// edition is not on the roster, and is refused.</summary>
    private async Task<(EventEdition Edition, CustodyRosterRow Row, DateTime LocalNow)> LoadAsync(Guid registrationId, DateOnly? day)
    {
        var registration = await registrationDao.RetrieveByIdAsync(registrationId) ?? throw new NotFoundException("Not found.");
        var edition = await EnabledEditionAsync(registration.EditionId);
        var localNow = CustodyRules.LocalNow(edition, clock.GetUtcNow().UtcDateTime);
        var row = (await custodyDao.RetrieveRosterAsync(edition.Id, day ?? DateOnly.FromDateTime(localNow), CustodyRules.MaxAge, CustodyRules.MaxCampAge, null, registrationId)).FirstOrDefault()
            ?? throw new AppException($"Only walk-in children aged {CustodyRules.MaxAge} or under and campers aged {CustodyRules.MaxCampAge} or under, with a live registration, are checked in and out.",
                isConflict: true, code: "not_on_roster");
        return (edition, row, localNow);
    }

    private async Task<CustodyRosterRow> ReloadAsync(EventEdition edition, Guid registrationId, DateOnly day)
        => (await custodyDao.RetrieveRosterAsync(edition.Id, day, CustodyRules.MaxAge, CustodyRules.MaxCampAge, null, registrationId)).Single();

    private static bool IsEventDay(EventEdition edition, DateOnly day) => edition.Days.Any(d => d.Day == day);

    private static string FullName(CustodyRosterRow row) => $"{row.GivenName} {row.FamilyName}".Trim();

    private static CheckinRowDto ToRow(CustodyRosterRow r, DateOnly day, DateTime localNow, EventEdition edition) => new()
    {
        RegistrationId = r.RegistrationId, Reference = r.Reference, PersonId = r.PersonId, Name = FullName(r), Age = r.AgeOnReferenceDate,
        ParticipationMode = r.ParticipationMode, Status = CustodyRules.Status(r, day, localNow, edition.PickupWindowEnd),
        CheckedInAt = r.CheckedInAt, CheckedOutAt = r.CheckedOutAt, CollectedBy = r.CollectorName, HasHealthFlags = r.HasHealthFlags,
        Blocked = CustodyRules.Blocked(r)
    };

    private async Task<string?> NameOfAsync(Guid personId)
        => await personDao.RetrieveByIdAsync(personId) is { } p ? $"{p.GivenName} {p.FamilyName}".Trim() : null;

    /// <summary>Who may collect the child on <paramref name="day"/>: their guardians, the pick-up persons each guardian's family
    /// named (the portal's "Pick-up persons"), and any collector named for the child who is valid that day.</summary>
    private async Task<List<AllowedCollectorDto>> AllowedCollectorsAsync(Guid childPersonId, DateOnly day, bool withPhones)
    {
        var list = new List<AllowedCollectorDto>();
        var guardians = await guardianDao.RetrieveGuardiansAsync(childPersonId);
        foreach (var g in guardians)
            list.Add(new() { Source = CollectorSource.Guardian, Id = g.PersonId, Name = $"{g.GivenName} {g.FamilyName}".Trim(), Relationship = Relationship(g.Relationship) });
        foreach (var g in guardians)
            foreach (var c in await emergencyContactDao.RetrieveForFamilyAsync(g.PersonId))
                list.Add(new()
                {
                    Source = CollectorSource.PickupPerson, Id = c.Id, Name = c.FullName, Relationship = c.Relationship,
                    Phone = withPhones ? encryptor.DecryptString(c.PhoneEncrypted) : null
                });
        foreach (var c in await collectorDao.RetrieveForChildAsync(childPersonId))
            if (c.ValidDays is null || c.ValidDays.Count == 0 || c.ValidDays.Contains(day))
                list.Add(new()
                {
                    Source = CollectorSource.Collector, Id = c.Id, Name = c.FullName, Relationship = c.Relationship,
                    Phone = withPhones ? encryptor.DecryptString(c.PhoneEncrypted) : null
                });
        return list;
    }

    private static string Relationship(string declared) => declared switch
    {
        nameof(GuardianRelationship.LegalGuardian) => "Legal guardian",
        nameof(GuardianRelationship.OtherRelative) => "Relative",
        "" => "Guardian",
        _ => declared
    };

    /// <summary>Emails each guardian who has an address, after the change is saved. A failed email never undoes a check-in or
    /// checkout; the officer is told what happened.</summary>
    private async Task<string> NotifyAsync(EventEdition edition, CustodyRosterRow child, CustodyEmailKind kind, DateTime utc,
        string? broughtBy, string? collectorName, string? collectorRelationship)
    {
        try
        {
            var sent = new List<string>();
            var failed = 0;
            foreach (var g in await guardianDao.RetrieveGuardiansAsync(child.PersonId))
            {
                var address = (await accountDao.RetrieveByPersonIdAsync(g.PersonId))?.Email ?? (await contactDao.RetrieveEmailAsync(g.PersonId))?.Value;
                if (address is null || sent.Contains(address, StringComparer.OrdinalIgnoreCase)) continue;
                var model = new CustodyEmailModel(kind, g.GivenName, child.GivenName, FullName(child), child.Reference, edition.Name, edition.Venue?.Name,
                    CustodyRules.ToLocal(edition, utc), broughtBy, collectorName, collectorRelationship);
                if (await email.SendEmailAsync(new Mailer(address, g.GivenName), null, CustodyEmail.Subject(model), CustodyEmail.Render(model, mailOptions.Value.WebBaseUrl)))
                    sent.Add(address);
                else failed++;
            }
            if (sent.Count > 0) return $"The parent was emailed at {string.Join(", ", sent)}." + (failed > 0 ? " One email could not be sent." : "");
            return failed > 0 ? "The email to the parent could not be sent." : "The parent has no email address on file, so no email was sent.";
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The custody email for registration {Registration} could not be sent.", child.Reference);
            return "The email to the parent could not be sent.";
        }
    }
}
