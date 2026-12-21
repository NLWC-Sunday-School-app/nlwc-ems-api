using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using nlwc.ems.Core.Models;

namespace nlwc.ems.Data.EFCore.Implementations;

public class CustodyDao(EmsDbContext dbContext, IHttpContextAccessor httpContextAccessor, IAuditEventPublisher auditEventPublisher)
    : BaseDao<EmsDbContext, DayAttendance>(dbContext, httpContextAccessor, auditEventPublisher), ICustodyDao
{
    public async Task<List<CustodyRosterRow>> RetrieveRosterAsync(Guid editionId, DateOnly day, int maxAge, int maxCampAge, string? text, Guid? registrationId = null)
    {
        // A List, not an array: on C# 14 an array's Contains binds to the span overload, which EF Core cannot translate.
        var live = new List<RegistrationState> { RegistrationState.Submitted, RegistrationState.NeedsAction, RegistrationState.Confirmed, RegistrationState.Completed };
        var regs = from r in DbContext.Set<Registration>().AsNoTracking()
                   join p in DbContext.Set<Person>().AsNoTracking() on r.PersonId equals p.Id
                   where r.EditionId == editionId && live.Contains(r.State) && r.AgeOnReferenceDate != null
                         && ((r.ParticipationMode == ParticipationMode.Day && r.AgeOnReferenceDate <= maxAge)
                             || (r.ParticipationMode == ParticipationMode.Camp && r.AgeOnReferenceDate <= maxCampAge))
                   select new { r, p };

        if (registrationId is { } only) regs = regs.Where(x => x.r.Id == only);
        if (!string.IsNullOrWhiteSpace(text))
        {
            var pattern = $"%{text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            regs = regs.Where(x => EF.Functions.Like(x.p.GivenName + " " + x.p.FamilyName, pattern) || EF.Functions.Like(x.r.Reference, pattern)
                || (from a in DbContext.Set<RegistrationActor>() join ap in DbContext.Set<Person>() on a.PersonId equals ap.Id
                    where a.RegistrationId == x.r.Id && a.Role == RegistrationRole.Registrant
                    select ap).Any(ap => EF.Functions.Like(ap.GivenName + " " + ap.FamilyName, pattern)));
        }

        var rows = await (from x in regs
                          let d = DbContext.Set<DayAttendance>().FirstOrDefault(a => a.RegistrationId == x.r.Id && a.Day == day)
                          let s = DbContext.Set<CampStay>().FirstOrDefault(a => a.RegistrationId == x.r.Id)
                          let decision = DbContext.Set<CampDecision>().Where(c => c.RegistrationId == x.r.Id)
                              .OrderByDescending(c => c.DateCreated).ThenByDescending(c => c.Id).FirstOrDefault()
                          orderby x.p.FamilyName, x.p.GivenName, x.r.Id
                          select new CustodyRosterRow
                          {
                              RegistrationId = x.r.Id, Reference = x.r.Reference, PersonId = x.p.Id, GivenName = x.p.GivenName, FamilyName = x.p.FamilyName,
                              AgeOnReferenceDate = x.r.AgeOnReferenceDate, Gender = x.p.Gender, ParticipationMode = x.r.ParticipationMode, State = x.r.State,
                              CampDecision = decision == null ? null : decision.Decision,
                              HasHealthFlags = DbContext.Set<HealthDisclosure>().Any(h => h.RegistrationId == x.r.Id && h.HasFlags),
                              RecordId = x.r.ParticipationMode == ParticipationMode.Camp ? (s == null ? null : s.Id) : (d == null ? null : d.Id),
                              CheckedInAt = x.r.ParticipationMode == ParticipationMode.Camp ? (s == null ? null : s.CheckedInAt) : (d == null ? null : d.CheckedInAt),
                              CheckedOutAt = x.r.ParticipationMode == ParticipationMode.Camp ? (s == null ? null : s.CheckedOutAt) : (d == null ? null : d.CheckedOutAt),
                              CollectorName = x.r.ParticipationMode == ParticipationMode.Camp ? (s == null ? null : s.CollectorName) : (d == null ? null : d.CollectorName),
                          }).ToListAsync();
        return rows;
    }

    public async Task<List<AttendanceFact>> RetrieveAttendanceFactsAsync(Guid editionId)
    {
        var days = await (from a in DbContext.Set<DayAttendance>().AsNoTracking()
                          join r in DbContext.Set<Registration>().AsNoTracking() on a.RegistrationId equals r.Id
                          join p in DbContext.Set<Person>().AsNoTracking() on a.PersonId equals p.Id
                          where a.EditionId == editionId
                          select new AttendanceFact { Mode = ParticipationMode.Day, Day = a.Day, CheckedInAt = a.CheckedInAt, CheckedOutAt = a.CheckedOutAt,
                              Gender = p.Gender, Age = r.AgeOnReferenceDate, AgeBand = r.AgeBand }).ToListAsync();
        var stays = await (from a in DbContext.Set<CampStay>().AsNoTracking()
                           join r in DbContext.Set<Registration>().AsNoTracking() on a.RegistrationId equals r.Id
                           join p in DbContext.Set<Person>().AsNoTracking() on a.PersonId equals p.Id
                           where a.EditionId == editionId
                           select new AttendanceFact { Mode = ParticipationMode.Camp, CheckedInAt = a.CheckedInAt, CheckedOutAt = a.CheckedOutAt,
                               Gender = p.Gender, Age = r.AgeOnReferenceDate, AgeBand = r.AgeBand }).ToListAsync();
        return [.. days, .. stays];
    }

    public async Task<Dictionary<Guid, string>> RetrieveParentNamesAsync(List<Guid> registrationIds)
    {
        var rows = await (from a in DbContext.Set<RegistrationActor>().AsNoTracking()
                          join r in DbContext.Set<Registration>().AsNoTracking() on a.RegistrationId equals r.Id
                          join p in DbContext.Set<Person>().AsNoTracking() on a.PersonId equals p.Id
                          where registrationIds.Contains(a.RegistrationId) && a.PersonId != r.PersonId
                                && (a.Role == RegistrationRole.Guardian || a.Role == RegistrationRole.Registrant)
                          orderby a.DateCreated
                          select new { a.RegistrationId, Name = p.GivenName + " " + p.FamilyName }).ToListAsync();
        return rows.GroupBy(x => x.RegistrationId).ToDictionary(g => g.Key, g => g.First().Name);
    }

    public Task<DayAttendance?> RetrieveDayAsync(Guid registrationId, DateOnly day)
        => Query().FirstOrDefaultAsync(a => a.RegistrationId == registrationId && a.Day == day);

    public Task<CampStay?> RetrieveStayAsync(Guid registrationId)
        => DbContext.Set<CampStay>().AsNoTracking().FirstOrDefaultAsync(a => a.RegistrationId == registrationId);

    public Task<bool> TryInsertDayAsync(DayAttendance record) => TryInsertAsync(record, "ix_day_attendances_one_per_day");

    public Task<bool> TryInsertStayAsync(CampStay record) => TryInsertAsync(record, "ix_camp_stays_one_per_registration");

    private async Task<bool> TryInsertAsync<T>(T record, string uniqueIndex) where T : CustodyRecord
    {
        StampNew(record);
        DbContext.Set<T>().Add(record);
        try
        {
            await DbContext.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is MySqlException { ErrorCode: MySqlErrorCode.DuplicateKeyEntry } m && m.Message.Contains(uniqueIndex))
        {
            DbContext.Entry(record).State = EntityState.Detached;
            return false;
        }
    }

    public async Task<bool> TryCheckOutAsync<T>(T record) where T : CustodyRecord
    {
        var now = DateTime.UtcNow;
        var (by, ip) = (CurrentUserId, CurrentIp);
        var changed = await DbContext.Set<T>()
            .Where(r => r.Id == record.Id && r.CheckedOutAt == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(r => r.CheckedOutAt, record.CheckedOutAt)
                .SetProperty(r => r.CheckedOutBy, record.CheckedOutBy)
                .SetProperty(r => r.CollectorSource, record.CollectorSource)
                .SetProperty(r => r.CollectorSourceId, record.CollectorSourceId)
                .SetProperty(r => r.CollectorName, record.CollectorName)
                .SetProperty(r => r.CollectorRelationship, record.CollectorRelationship)
                .SetProperty(r => r.IdentityVerified, record.IdentityVerified)
                .SetProperty(r => r.ReleaseApprovedBy, record.ReleaseApprovedBy)
                .SetProperty(r => r.ReleaseReason, record.ReleaseReason)
                .SetProperty(r => r.DateModified, now)
                .SetProperty(r => r.ModifiedBy, by)
                .SetProperty(r => r.ModifiedByIp, ip));
        return changed == 1;
    }

    public async Task<bool> TryUndoCheckOutAsync<T>(Guid recordId) where T : CustodyRecord
    {
        var now = DateTime.UtcNow;
        var (by, ip) = (CurrentUserId, CurrentIp);
        var changed = await DbContext.Set<T>()
            .Where(r => r.Id == recordId && r.CheckedOutAt != null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(r => r.CheckedOutAt, (DateTime?)null)
                .SetProperty(r => r.CheckedOutBy, (Guid?)null)
                .SetProperty(r => r.CollectorSource, (CollectorSource?)null)
                .SetProperty(r => r.CollectorSourceId, (Guid?)null)
                .SetProperty(r => r.CollectorName, (string?)null)
                .SetProperty(r => r.CollectorRelationship, (string?)null)
                .SetProperty(r => r.IdentityVerified, false)
                .SetProperty(r => r.ReleaseApprovedBy, (Guid?)null)
                .SetProperty(r => r.ReleaseReason, (string?)null)
                .SetProperty(r => r.DateModified, now)
                .SetProperty(r => r.ModifiedBy, by)
                .SetProperty(r => r.ModifiedByIp, ip));
        return changed == 1;
    }

    public async Task<bool> TryDeleteOpenAsync<T>(Guid recordId) where T : CustodyRecord
        => await DbContext.Set<T>().Where(r => r.Id == recordId && r.CheckedOutAt == null).ExecuteDeleteAsync() == 1;
}
