using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using nlwc.ems.Core.Models;

namespace nlwc.ems.Data.EFCore.Implementations;

public class GuardianAuthorizationDao(EmsDbContext dbContext, IHttpContextAccessor httpContextAccessor, IAuditEventPublisher auditEventPublisher)
    : BaseDao<EmsDbContext, GuardianAuthorization>(dbContext, httpContextAccessor, auditEventPublisher), IGuardianAuthorizationDao
{
    public Task<GuardianAuthorization?> RetrieveActiveAsync(Guid guardianPersonId, Guid dependantPersonId)
        => Query().FirstOrDefaultAsync(g => g.GuardianPersonId == guardianPersonId && g.DependantPersonId == dependantPersonId && g.RevokedAt == null);

    public Task<List<DependantRow>> RetrieveDependantsAsync(Guid guardianPersonId)
        => (from g in Query()
            join p in DbContext.Set<Person>().AsNoTracking() on g.DependantPersonId equals p.Id
            where g.GuardianPersonId == guardianPersonId && g.RevokedAt == null
            orderby p.DateOfBirth
            select new DependantRow
            {
                PersonId = p.Id, GivenName = p.GivenName, FamilyName = p.FamilyName,
                DateOfBirth = p.DateOfBirth, Gender = p.Gender, Relationship = g.DeclaredRelationship
            }).ToListAsync();

    public Task InsertDependantAsync(Person dependant, GuardianAuthorization authorization, PersonRelationship relationship)
        => InTransactionAsync(async () =>
        {
            StampNew(dependant);
            DbContext.Set<Person>().Add(dependant);
            DbContext.Set<PersonRelationship>().Add(Stamped(relationship));
            await DbContext.SaveChangesAsync();
            await InsertAsync(authorization);   // audited as a Create by BaseDao
        });

    public Task<List<GuardianRow>> RetrieveGuardiansAsync(Guid dependantPersonId)
        => (from g in Query()
            join p in DbContext.Set<Person>().AsNoTracking() on g.GuardianPersonId equals p.Id
            where g.DependantPersonId == dependantPersonId && g.RevokedAt == null
            orderby g.DateCreated, g.Id
            select new GuardianRow { PersonId = p.Id, GivenName = p.GivenName, FamilyName = p.FamilyName, Relationship = g.DeclaredRelationship }).ToListAsync();

    private PersonRelationship Stamped(PersonRelationship r)
    {
        StampNew(r);
        return r;
    }
}

public class AuthorizedCollectorDao(EmsDbContext dbContext, IHttpContextAccessor httpContextAccessor, IAuditEventPublisher auditEventPublisher)
    : BaseDao<EmsDbContext, AuthorizedCollector>(dbContext, httpContextAccessor, auditEventPublisher), IAuthorizedCollectorDao
{
    public Task<List<AuthorizedCollector>> RetrieveForChildAsync(Guid childPersonId)
        => Query().Where(c => c.ChildPersonId == childPersonId && c.RemovedAt == null).OrderBy(c => c.DateCreated).ToListAsync();
}

public class EmergencyContactDao(EmsDbContext dbContext, IHttpContextAccessor httpContextAccessor, IAuditEventPublisher auditEventPublisher)
    : BaseDao<EmsDbContext, EmergencyContact>(dbContext, httpContextAccessor, auditEventPublisher), IEmergencyContactDao
{
    public Task<List<EmergencyContact>> RetrieveForFamilyAsync(Guid holderPersonId)
        => Query().Where(c => c.PersonId == holderPersonId).OrderBy(c => c.DateCreated).ThenBy(c => c.Id).ToListAsync();

    public Task<int> CountForFamilyAsync(Guid holderPersonId) => Query().CountAsync(c => c.PersonId == holderPersonId);

    public Task DeleteAsync(Guid holderPersonId, Guid contactId)
        => DbContext.Set<EmergencyContact>().Where(c => c.PersonId == holderPersonId && c.Id == contactId).ExecuteDeleteAsync();
}

public class StaffPeopleDao(EmsDbContext dbContext, IHttpContextAccessor httpContextAccessor, IAuditEventPublisher auditEventPublisher)
    : BaseDao<EmsDbContext, PersonRelationship>(dbContext, httpContextAccessor, auditEventPublisher), IStaffPeopleDao
{
    private IQueryable<StaffPersonRow> Rows() => DbContext.Set<Person>().AsNoTracking().Where(p => p.MergedIntoPersonId == null).Select(p => new StaffPersonRow
    {
        Id = p.Id, DateCreated = p.DateCreated, GivenName = p.GivenName, FamilyName = p.FamilyName, DateOfBirth = p.DateOfBirth, City = p.City, Country = p.Country,
        Registrations = DbContext.Set<Registration>().Count(r => r.PersonId == p.Id)
    });

    public async Task<PagerEntity<StaffPersonRow>> SearchAsync(string? text, int page, int max)
    {
        var query = Rows();
        if (!string.IsNullOrWhiteSpace(text))
        {
            var pattern = $"%{text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            query = query.Where(p => EF.Functions.Like(p.GivenName + " " + p.FamilyName, pattern));
        }
        var count = await query.CountAsync();
        var data = await query.OrderByDescending(p => p.DateCreated).ThenBy(p => p.Id).Skip(page * max).Take(max).ToListAsync();
        return new PagerEntity<StaffPersonRow> { Page = page, Max = max, Count = count, Data = data };
    }

    public async Task<StaffPersonDetailRow?> RetrieveDetailAsync(Guid personId)
    {
        var person = await DbContext.Set<Person>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == personId);
        if (person is null) return null;
        var people = DbContext.Set<Person>().AsNoTracking();
        var rels = DbContext.Set<PersonRelationship>().AsNoTracking();
        // From == this person: a spouse, or the guardian this person depends on. To == this person with DependantOf: their dependants.
        var outgoing = await (from r in rels join o in people on r.ToPersonId equals o.Id where r.FromPersonId == personId
                              select new StaffPersonRelationRow { Relation = r.Kind == RelationshipKind.Spouse ? "Spouse" : "Guardian", PersonId = o.Id, Name = o.GivenName + " " + o.FamilyName }).ToListAsync();
        var incoming = await (from r in rels join o in people on r.FromPersonId equals o.Id where r.ToPersonId == personId && r.Kind == RelationshipKind.DependantOf
                              select new StaffPersonRelationRow { Relation = "Dependant", PersonId = o.Id, Name = o.GivenName + " " + o.FamilyName }).ToListAsync();
        var registrations = await (from r in DbContext.Set<Registration>().AsNoTracking()
                                   join e in DbContext.Set<EventEdition>().AsNoTracking() on r.EditionId equals e.Id
                                   where r.PersonId == personId
                                   orderby r.DateCreated descending
                                   select new StaffPersonRegistrationRow { Id = r.Id, Reference = r.Reference, EditionName = e.Name, State = r.State, Mode = r.ParticipationMode }).ToListAsync();
        var mergedInto = person.MergedIntoPersonId is { } into
            ? await people.Where(o => o.Id == into).Select(o => new StaffPersonRelationRow { Relation = "MergedInto", PersonId = o.Id, Name = o.GivenName + " " + o.FamilyName }).FirstOrDefaultAsync()
            : null;
        return new StaffPersonDetailRow { Person = person, Relations = [.. outgoing, .. incoming], Registrations = registrations, MergedInto = mergedInto };
    }

    public async Task<List<DuplicatePairRow>> RetrieveDuplicatesAsync(int max)
    {
        var people = DbContext.Set<Person>().AsNoTracking().Where(p => p.MergedIntoPersonId == null);
        var dismissed = DbContext.Set<DuplicateDismissal>().AsNoTracking();
        var pairs = await (from a in people
                           join b in people on new { a.DateOfBirth, Family = a.FamilyName.ToLower() } equals new { b.DateOfBirth, Family = b.FamilyName.ToLower() }
                           where a.Id.CompareTo(b.Id) < 0 && a.DateOfBirth != null
                              && (a.GivenName.ToLower() == b.GivenName.ToLower() || EF.Functions.Like(a.GivenName, b.GivenName + "%") || EF.Functions.Like(b.GivenName, a.GivenName + "%"))
                              && !dismissed.Any(d => d.PersonAId == a.Id && d.PersonBId == b.Id)
                           orderby a.FamilyName, a.GivenName
                           select new { A = a.Id, B = b.Id }).Take(max).ToListAsync();
        if (pairs.Count == 0) return [];
        var ids = pairs.SelectMany(p => new[] { p.A, p.B }).Distinct().ToList();
        var rows = await Rows().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
        return pairs.Select(p => new DuplicatePairRow { A = rows[p.A], B = rows[p.B] }).ToList();
    }

    public async Task InsertDismissalAsync(DuplicateDismissal dismissal)
    {
        StampNew(dismissal);
        DbContext.Set<DuplicateDismissal>().Add(dismissal);
        await DbContext.SaveChangesAsync();
    }

    public async Task<Guid?> RetrieveSpouseIdAsync(Guid personId)
        => await Query().Where(r => r.FromPersonId == personId && r.Kind == RelationshipKind.Spouse).Select(r => (Guid?)r.ToPersonId).FirstOrDefaultAsync();

    public Task PairSpousesAsync(Guid a, Guid b)
        => InTransactionAsync(async () =>
        {
            foreach (var (from, to) in new[] { (a, b), (b, a) })
            {
                var row = new PersonRelationship { Id = Guid.NewGuid(), FromPersonId = from, ToPersonId = to, Kind = RelationshipKind.Spouse };
                StampNew(row);
                DbContext.Set<PersonRelationship>().Add(row);
            }
            await DbContext.SaveChangesAsync();
        });

    public Task UnpairSpousesAsync(Guid a, Guid b)
        => InTransactionAsync(async () =>
        {
            var rows = await DbContext.Set<PersonRelationship>()
                .Where(r => r.Kind == RelationshipKind.Spouse && ((r.FromPersonId == a && r.ToPersonId == b) || (r.FromPersonId == b && r.ToPersonId == a))).ToListAsync();
            DbContext.Set<PersonRelationship>().RemoveRange(rows);
            await DbContext.SaveChangesAsync();
        });

    // A List, not an array: on C# 14 an array's Contains binds to the span overload, which EF Core cannot translate inside a query.
    private static readonly List<RegistrationState> Dead = [RegistrationState.Cancelled, RegistrationState.Rejected, RegistrationState.Expired];

    public async Task<Dictionary<string, int>> MergeAsync(Guid survivorId, Guid mergedId, Action<PersonMergeFacts> check)
    {
        var moved = new Dictionary<string, int>();
        await InTransactionAsync(async () =>
        {
            moved.Clear();
            DbContext.ChangeTracker.Clear();
            // Both rows locked, so two staff merging overlapping pairs at once are serialised and the facts below stay true.
            var people = await DbContext.Set<Person>().FromSql($"SELECT * FROM people WHERE id IN ({survivorId}, {mergedId}) FOR UPDATE").AsTracking().ToListAsync();
            var survivor = people.FirstOrDefault(p => p.Id == survivorId) ?? throw new NotFoundException("Person not found.");
            var merged = people.FirstOrDefault(p => p.Id == mergedId) ?? throw new NotFoundException("Person not found.");

            check(await FactsAsync(survivor, merged));

            var now = DateTime.UtcNow;
            void Count(string table, int n) { if (n > 0) moved[table] = moved.GetValueOrDefault(table) + n; }

            // Identity: the sign-in, verified contacts and claim invitations follow the human.
            Count("accounts", await DbContext.Set<Account>().Where(x => x.PersonId == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.PersonId, survivorId).SetProperty(x => x.DateModified, now)));
            Count("verified_contacts", await DbContext.Set<VerifiedContact>().Where(x => x.PersonId == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.PersonId, survivorId).SetProperty(x => x.DateModified, now)));
            Count("account_claims", await DbContext.Set<AccountClaim>().Where(x => x.PersonId == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.PersonId, survivorId).SetProperty(x => x.DateModified, now)));

            // Registrations and everything recorded against them. A live clash was refused above, so the one-active index holds.
            Count("registrations", await DbContext.Set<Registration>().Where(x => x.PersonId == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.PersonId, survivorId).SetProperty(x => x.DateModified, now)));
            var actors = DbContext.Set<RegistrationActor>();
            // Both already on the same registration in the same role: the survivor's row stands. (Ids first: MySQL can't delete from a table it reads in a subquery.)
            var both = await actors.Where(x => x.PersonId == mergedId && actors.Any(y => y.PersonId == survivorId && y.RegistrationId == x.RegistrationId && y.Role == x.Role)).Select(x => x.Id).ToListAsync();
            if (both.Count > 0) Count("registration_actors", await actors.Where(x => both.Contains(x.Id)).ExecuteDeleteAsync());
            Count("registration_actors", await actors.Where(x => x.PersonId == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.PersonId, survivorId).SetProperty(x => x.DateModified, now)));
            Count("registration_status_histories", await DbContext.Set<RegistrationStatusHistory>().Where(x => x.ActorPersonId == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.ActorPersonId, survivorId)));
            Count("invitations", await DbContext.Set<Invitation>().Where(x => x.InvitedBy == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.InvitedBy, survivorId)));
            Count("consent_records", await DbContext.Set<ConsentRecord>().Where(x => x.PersonId == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.PersonId, survivorId)));
            Count("consent_records", await DbContext.Set<ConsentRecord>().Where(x => x.AnsweredBy == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.AnsweredBy, survivorId)));
            Count("camp_decisions", await DbContext.Set<CampDecision>().Where(x => x.DecidedBy == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.DecidedBy, survivorId)));
            Count("day_attendances", await RepointCustodyAsync(DbContext.Set<DayAttendance>(), mergedId, survivorId));
            Count("camp_stays", await RepointCustodyAsync(DbContext.Set<CampStay>(), mergedId, survivorId));

            // Family. Collectors and emergency contacts are plain lists; relationships and guardian authorizations may already exist
            // for the survivor, and then the merged copy is dropped (relationship) or revoked (authorization, so its history stays).
            Count("authorized_collectors", await DbContext.Set<AuthorizedCollector>().Where(x => x.ChildPersonId == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.ChildPersonId, survivorId).SetProperty(x => x.DateModified, now)));
            Count("emergency_contacts", await DbContext.Set<EmergencyContact>().Where(x => x.PersonId == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.PersonId, survivorId).SetProperty(x => x.DateModified, now)));

            var rels = DbContext.Set<PersonRelationship>();
            foreach (var r in await rels.AsTracking().Where(r => r.FromPersonId == mergedId || r.ToPersonId == mergedId).ToListAsync())
            {
                var from = r.FromPersonId == mergedId ? survivorId : r.FromPersonId;
                var to = r.ToPersonId == mergedId ? survivorId : r.ToPersonId;
                if (from == to || await rels.AnyAsync(x => x.FromPersonId == from && x.ToPersonId == to && x.Kind == r.Kind)) rels.Remove(r);
                else { r.FromPersonId = from; r.ToPersonId = to; r.DateModified = now; }
                Count("person_relationships", 1);
            }

            var auths = DbContext.Set<GuardianAuthorization>();
            foreach (var g in await auths.AsTracking().Where(g => g.GuardianPersonId == mergedId || g.DependantPersonId == mergedId).ToListAsync())
            {
                var guardian = g.GuardianPersonId == mergedId ? survivorId : g.GuardianPersonId;
                var dependant = g.DependantPersonId == mergedId ? survivorId : g.DependantPersonId;
                if (guardian == dependant) continue;   // refused above as relatives of each other; never written
                if (g.RevokedAt is null && await auths.AnyAsync(x => x.GuardianPersonId == guardian && x.DependantPersonId == dependant && x.RevokedAt == null)) g.RevokedAt = now;
                g.GuardianPersonId = guardian; g.DependantPersonId = dependant; g.DateModified = now;
                Count("guardian_authorizations", 1);
            }
            await DbContext.SaveChangesAsync();   // revocations land before any re-pointed live row could collide

            // "X is not the merged person" also means "X is not the survivor": carry each dismissal over, so the pair isn't offered again.
            var dismissals = DbContext.Set<DuplicateDismissal>();
            Count("duplicate_dismissals", await dismissals.Where(x => x.DismissedBy == mergedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.DismissedBy, survivorId)));
            foreach (var d in await dismissals.AsNoTracking().Where(d => d.PersonAId == mergedId || d.PersonBId == mergedId).ToListAsync())
            {
                var other = d.PersonAId == mergedId ? d.PersonBId : d.PersonAId;
                if (other == survivorId) continue;
                var (a, b) = other.CompareTo(survivorId) < 0 ? (other, survivorId) : (survivorId, other);
                if (await dismissals.AnyAsync(x => x.PersonAId == a && x.PersonBId == b)) continue;
                var copy = new DuplicateDismissal { Id = Guid.NewGuid(), PersonAId = a, PersonBId = b, Reason = d.Reason, DismissedBy = d.DismissedBy };
                StampNew(copy);
                dismissals.Add(copy);
                Count("duplicate_dismissals", 1);
            }

            // The survivor keeps its own answers and gains any the merged record had that it lacked.
            survivor.MiddleName ??= merged.MiddleName;
            survivor.DateOfBirth ??= merged.DateOfBirth;
            survivor.Gender ??= merged.Gender;
            survivor.MaritalStatus ??= merged.MaritalStatus;
            survivor.Country ??= merged.Country;
            survivor.City ??= merged.City;
            survivor.DateModified = now;
            survivor.ModifiedBy = CurrentUserId;
            survivor.ModifiedByIp = CurrentIp;

            merged.MergedIntoPersonId = survivorId;
            merged.Status = BaseStatus.Inactive;
            merged.DateModified = now;
            merged.ModifiedBy = CurrentUserId;
            merged.ModifiedByIp = CurrentIp;
            await DbContext.SaveChangesAsync();
        });
        DbContext.ChangeTracker.Clear();
        return moved;
    }

    private static async Task<int> RepointCustodyAsync<T>(DbSet<T> set, Guid from, Guid to) where T : CustodyRecord
        => await set.Where(x => x.PersonId == from).ExecuteUpdateAsync(u => u.SetProperty(x => x.PersonId, to))
         + await set.Where(x => x.CheckedInBy == from).ExecuteUpdateAsync(u => u.SetProperty(x => x.CheckedInBy, to))
         + await set.Where(x => x.CheckedOutBy == from).ExecuteUpdateAsync(u => u.SetProperty(x => x.CheckedOutBy, to))
         + await set.Where(x => x.ReleaseApprovedBy == from).ExecuteUpdateAsync(u => u.SetProperty(x => x.ReleaseApprovedBy, to));

    private async Task<PersonMergeFacts> FactsAsync(Person survivor, Person merged)
    {
        Guid s = survivor.Id, m = merged.Id;
        var accounts = await DbContext.Set<Account>().AsNoTracking().Where(a => a.PersonId == s || a.PersonId == m).Select(a => a.PersonId).ToListAsync();
        var live = DbContext.Set<Registration>().AsNoTracking().Where(r => !Dead.Contains(r.State));
        var clashing = await (from r in live
                              join e in DbContext.Set<EventEdition>().AsNoTracking() on r.EditionId equals e.Id
                              where r.PersonId == s && live.Any(o => o.PersonId == m && o.EditionId == r.EditionId)
                              select e.Name).Distinct().ToListAsync();
        var spouses = await DbContext.Set<PersonRelationship>().AsNoTracking()
            .Where(r => r.Kind == RelationshipKind.Spouse && (r.FromPersonId == s || r.FromPersonId == m)).Select(r => new { r.FromPersonId, r.ToPersonId }).ToListAsync();
        var related = await DbContext.Set<PersonRelationship>().AnyAsync(r => (r.FromPersonId == s && r.ToPersonId == m) || (r.FromPersonId == m && r.ToPersonId == s))
                   || await DbContext.Set<GuardianAuthorization>().AnyAsync(g => g.RevokedAt == null && ((g.GuardianPersonId == s && g.DependantPersonId == m) || (g.GuardianPersonId == m && g.DependantPersonId == s)));
        return new PersonMergeFacts
        {
            Survivor = survivor, Merged = merged,
            SurvivorHasAccount = accounts.Contains(s), MergedHasAccount = accounts.Contains(m),
            ClashingEditions = clashing,
            SurvivorSpouseId = spouses.FirstOrDefault(x => x.FromPersonId == s)?.ToPersonId,
            MergedSpouseId = spouses.FirstOrDefault(x => x.FromPersonId == m)?.ToPersonId,
            RelatedToEachOther = related
        };
    }
}
