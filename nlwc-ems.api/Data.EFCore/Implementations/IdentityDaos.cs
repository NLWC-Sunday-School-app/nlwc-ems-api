using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using nlwc.ems.Core.Models;

namespace nlwc.ems.Data.EFCore.Implementations;

public class PersonDao(EmsDbContext dbContext, IHttpContextAccessor httpContextAccessor, IAuditEventPublisher auditEventPublisher)
    : BaseDao<EmsDbContext, Person>(dbContext, httpContextAccessor, auditEventPublisher), IPersonDao;

public class VerifiedContactDao(EmsDbContext dbContext, IHttpContextAccessor httpContextAccessor, IAuditEventPublisher auditEventPublisher)
    : BaseDao<EmsDbContext, VerifiedContact>(dbContext, httpContextAccessor, auditEventPublisher), IVerifiedContactDao
{
    public Task<bool> ExistsAsync(ContactKind kind, string value) => Query().AnyAsync(c => c.Kind == kind && c.Value == value);

    public Task<VerifiedContact?> RetrieveEmailAsync(Guid personId)
        => Query().Where(c => c.PersonId == personId && c.Kind == ContactKind.Email).OrderByDescending(c => c.VerifiedAt != null).ThenBy(c => c.DateCreated)
            .FirstOrDefaultAsync();

    public Task<VerifiedContact?> RetrievePhoneAsync(Guid personId)
        => Query().Where(c => c.PersonId == personId && c.Kind == ContactKind.Phone).OrderByDescending(c => c.VerifiedAt != null).ThenBy(c => c.DateCreated)
            .FirstOrDefaultAsync();

    public Task<bool> HeldByAnotherAsync(ContactKind kind, string value, Guid personId)
        => Query().AnyAsync(c => c.Kind == kind && c.Value == value && c.PersonId != personId);
}

/// <summary>One transaction around work that spans several DAOs; <c>BaseDao.InTransactionAsync</c> and the audit append join it.</summary>
public class UnitOfWork(EmsDbContext dbContext) : IUnitOfWork
{
    public async Task<T> RunAsync<T>(Func<Task<T>> work)
    {
        if (dbContext.Database.CurrentTransaction is not null) return await work();
        var strategy = dbContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
            try
            {
                var result = await work();
                await transaction.CommitAsync();
                return result;
            }
            catch
            {
                // Entities from the failed attempt must not be saved by a later SaveChanges in the same request.
                dbContext.ChangeTracker.Clear();
                throw;
            }
        });
    }
}

public class AccountDao(EmsDbContext dbContext, IHttpContextAccessor httpContextAccessor, IAuditEventPublisher auditEventPublisher)
    : BaseDao<EmsDbContext, Account>(dbContext, httpContextAccessor, auditEventPublisher), IAccountDao
{
    public Task<Account?> RetrieveByEmailAsync(string email) => Query().FirstOrDefaultAsync(a => a.Email == email);

    public Task<Account?> RetrieveByPersonIdAsync(Guid personId) => Query().FirstOrDefaultAsync(a => a.PersonId == personId);

    public async Task<AccountWithPerson?> RetrieveWithPersonByEmailAsync(string email)
    {
        var found = await (from a in Query()
                           join p in DbContext.Set<Person>().AsNoTracking() on a.PersonId equals p.Id
                           where a.Email == email
                           select new { Account = a, Person = p }).FirstOrDefaultAsync();
        return found is null ? null : new AccountWithPerson(found.Account, found.Person);
    }

    private IQueryable<RoleGrant> ActiveGrants()
    {
        var now = DateTime.UtcNow;
        return DbContext.Set<RoleGrant>().AsNoTracking().Where(g => g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > now));
    }

    /// <summary>Every account as a list row, without its roles (see <see cref="FillRolesAsync"/>).</summary>
    private IQueryable<StaffAccountRow> Rows() =>
        from a in DbContext.Set<Account>().AsNoTracking()
        join p in DbContext.Set<Person>().AsNoTracking() on a.PersonId equals p.Id
        select new StaffAccountRow
        {
            AccountId = a.Id, PersonId = p.Id, Email = a.Email, GivenName = p.GivenName, FamilyName = p.FamilyName,
            Status = a.Status, DateCreated = a.DateCreated, HasPassword = a.PasswordHash != null, HasGoogle = a.GoogleSub != null,
            LockedUntil = a.LockedUntil,
            EmailVerified = DbContext.Set<VerifiedContact>().Any(c => c.PersonId == a.PersonId && c.Kind == ContactKind.Email && c.Value == a.Email && c.VerifiedAt != null),
            MfaEnabled = DbContext.Set<MfaFactor>().Any(f => f.AccountId == a.Id && f.ConfirmedAt != null),
            LastSeenAt = DbContext.Set<AuthSession>().Where(s => s.AccountId == a.Id).Max(s => (DateTime?)s.LastSeenAt)
        };

    // Roles in a second query: a collection inside a paged projection is easy for the provider to get wrong.
    private async Task FillRolesAsync(IReadOnlyCollection<StaffAccountRow> rows)
    {
        var ids = rows.Select(r => r.AccountId).ToList();
        var held = await (from g in ActiveGrants()
                          join r in DbContext.Set<Role>().AsNoTracking() on g.RoleId equals r.Id
                          where ids.Contains(g.AccountId)
                          select new { g.AccountId, r.Name }).ToListAsync();
        var byAccount = held.GroupBy(h => h.AccountId).ToDictionary(g => g.Key, g => g.Select(h => h.Name).Distinct().Order().ToList());
        foreach (var row in rows) row.Roles = byAccount.GetValueOrDefault(row.AccountId) ?? [];
    }

    public async Task<PagerEntity<StaffAccountRow>> SearchAsync(string? text, bool staffOnly, int page, int max)
    {
        var query = Rows();
        if (!string.IsNullOrWhiteSpace(text))
        {
            var pattern = $"%{text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            query = query.Where(r => EF.Functions.Like(r.GivenName + " " + r.FamilyName, pattern) || EF.Functions.Like(r.Email, pattern));
        }
        if (staffOnly)
        {
            var grants = ActiveGrants();
            query = query.Where(r => grants.Any(g => g.AccountId == r.AccountId));
        }

        var count = await query.CountAsync();
        var rows = await query.OrderByDescending(r => r.DateCreated).ThenBy(r => r.AccountId).Skip(page * max).Take(max).ToListAsync();
        await FillRolesAsync(rows);
        return new PagerEntity<StaffAccountRow> { Page = page, Max = max, Count = count, Data = rows };
    }

    public async Task<StaffAccountDetailRow?> RetrieveStaffDetailAsync(Guid accountId)
    {
        var summary = await Rows().FirstOrDefaultAsync(r => r.AccountId == accountId);
        if (summary is null) return null;
        await FillRolesAsync([summary]);

        var account = await Query().FirstAsync(a => a.Id == accountId);
        var person = await DbContext.Set<Person>().AsNoTracking().FirstAsync(p => p.Id == summary.PersonId);
        var mfaConfirmedAt = await DbContext.Set<MfaFactor>().AsNoTracking()
            .Where(f => f.AccountId == accountId && f.ConfirmedAt != null).MaxAsync(f => f.ConfirmedAt);
        var contacts = await DbContext.Set<VerifiedContact>().AsNoTracking().Where(c => c.PersonId == summary.PersonId)
            .OrderBy(c => c.Kind).ThenBy(c => c.Value)
            .Select(c => new StaffAccountContactRow { Kind = c.Kind, Value = c.Value, VerifiedAt = c.VerifiedAt }).ToListAsync();
        var grants = await (from g in DbContext.Set<RoleGrant>().AsNoTracking()
                            join r in DbContext.Set<Role>().AsNoTracking() on g.RoleId equals r.Id
                            join e in DbContext.Set<EventEdition>().AsNoTracking() on g.EditionId equals e.Id into editions
                            from e in editions.DefaultIfEmpty()
                            join granter in DbContext.Set<Account>().AsNoTracking() on g.GrantedBy equals granter.Id into granters
                            from granter in granters.DefaultIfEmpty()
                            where g.AccountId == accountId
                            orderby g.DateCreated descending
                            select new StaffAccountGrantRow
                            {
                                Id = g.Id, Role = r.Name, EditionName = e == null ? null : e.Name, Reason = g.Reason, GrantedByEmail = granter == null ? null : granter.Email,
                                GrantedAt = g.DateCreated, ExpiresAt = g.ExpiresAt, RevokedAt = g.RevokedAt
                            }).ToListAsync();
        var sessions = await DbContext.Set<AuthSession>().AsNoTracking().Where(s => s.AccountId == accountId)
            .OrderByDescending(s => s.LastSeenAt).Take(10)
            .Select(s => new StaffAccountSessionRow
            {
                Surface = s.Surface, StartedAt = s.DateCreated, LastSeenAt = s.LastSeenAt, IdleExpiresAt = s.IdleExpiresAt,
                AbsoluteExpiresAt = s.AbsoluteExpiresAt, RevokedAt = s.RevokedAt, MfaVerified = s.MfaVerifiedAt != null
            }).ToListAsync();

        return new StaffAccountDetailRow
        {
            Summary = summary, Person = person, FailedLogins = account.FailedLogins, MfaConfirmedAt = mfaConfirmedAt,
            Contacts = contacts, Grants = grants, Sessions = sessions
        };
    }

    public Task<bool> EmailExistsAsync(string email) => DbContext.Set<Account>().AnyAsync(a => a.Email == email);

    public Task InsertWithPersonAsync(Person person, Account account, VerifiedContact contact, EmailVerification verification)
        => InTransactionAsync(async () =>
        {
            foreach (var e in new BaseEntity[] { person, account, contact, verification }) StampNew(e);
            DbContext.Set<Person>().Add(person);
            DbContext.Set<Account>().Add(account);
            DbContext.Set<VerifiedContact>().Add(contact);
            DbContext.Set<EmailVerification>().Add(verification);
            await DbContext.SaveChangesAsync();
        });

    public async Task RegisterFailedLoginAsync(Guid accountId, int maxFailures, DateTime lockUntil)
    {
        var now = DateTime.UtcNow;
        await DbContext.Set<Account>().Where(a => a.Id == accountId)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.FailedLogins, a => a.FailedLogins + 1).SetProperty(a => a.DateModified, now));
        await DbContext.Set<Account>().Where(a => a.Id == accountId && a.FailedLogins >= maxFailures)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.LockedUntil, lockUntil));
    }

    public Task<Account?> RetrieveByGoogleSubAsync(string sub) => Query().FirstOrDefaultAsync(a => a.GoogleSub == sub);

    public Task<bool> HasVerifiedEmailAsync(Guid accountId)
        => (from c in DbContext.Set<VerifiedContact>()
            join a in DbContext.Set<Account>() on c.PersonId equals a.PersonId
            where a.Id == accountId && c.Kind == ContactKind.Email && c.Value == a.Email && c.VerifiedAt != null
            select c.Id).AnyAsync();

    public async Task<bool> LinkGoogleAsync(Guid accountId, string sub)
    {
        var now = DateTime.UtcNow;
        try
        {
            return await DbContext.Set<Account>().Where(a => a.Id == accountId && a.GoogleSub == null)
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.GoogleSub, sub).SetProperty(a => a.DateModified, now)) == 1;
        }
        catch (DbUpdateException)
        {
            return false; // the unique index: this Google identity already belongs to another account
        }
    }

    public Task InsertGoogleAccountAsync(Person person, Account account, VerifiedContact verifiedContact)
        => InTransactionAsync(async () =>
        {
            foreach (var e in new BaseEntity[] { person, account, verifiedContact }) StampNew(e);
            DbContext.Set<Person>().Add(person);
            DbContext.Set<Account>().Add(account);
            DbContext.Set<VerifiedContact>().Add(verifiedContact);
            await DbContext.SaveChangesAsync();
        });

    public Task ResetFailedLoginsAsync(Guid accountId)
        => DbContext.Set<Account>().Where(a => a.Id == accountId && (a.FailedLogins != 0 || a.LockedUntil != null))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.FailedLogins, 0).SetProperty(a => a.LockedUntil, (DateTime?)null));
}

public class EmailVerificationDao(EmsDbContext dbContext, IHttpContextAccessor httpContextAccessor, IAuditEventPublisher auditEventPublisher)
    : BaseDao<EmsDbContext, EmailVerification>(dbContext, httpContextAccessor, auditEventPublisher), IEmailVerificationDao
{
    public async Task<bool> ConsumeAsync(string tokenHash)
    {
        var consumed = false;
        await InTransactionAsync(async () =>
        {
            var now = DateTime.UtcNow;
            var row = await Query().Where(v => v.TokenHash == tokenHash && v.UsedAt == null && v.ExpiresAt > now)
                .Select(v => new { v.Id, v.AccountId }).FirstOrDefaultAsync();
            if (row is null) return;

            // The used_at IS NULL guard makes a double-click or replay lose the race rather than verify twice.
            var claimed = await DbContext.Set<EmailVerification>().Where(v => v.Id == row.Id && v.UsedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(v => v.UsedAt, now).SetProperty(v => v.DateModified, now));
            if (claimed == 0) return;

            await (from c in DbContext.Set<VerifiedContact>()
                   join a in DbContext.Set<Account>() on c.PersonId equals a.PersonId
                   where a.Id == row.AccountId && c.Kind == ContactKind.Email && c.Value == a.Email
                   select c)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.VerifiedAt, now).SetProperty(c => c.DateModified, now));
            consumed = true;
        });
        return consumed;
    }
}

public class AuthSessionDao(EmsDbContext dbContext, IHttpContextAccessor httpContextAccessor, IAuditEventPublisher auditEventPublisher)
    : BaseDao<EmsDbContext, AuthSession>(dbContext, httpContextAccessor, auditEventPublisher), IAuthSessionDao
{
    public async Task<ResolvedSession?> RetrieveActiveAsync(string tokenHash)
    {
        var now = DateTime.UtcNow;
        return await (from s in Query()
                      join a in DbContext.Set<Account>().AsNoTracking() on s.AccountId equals a.Id
                      where s.TokenHash == tokenHash && s.RevokedAt == null && s.IdleExpiresAt > now && s.AbsoluteExpiresAt > now
                      select new ResolvedSession
                      {
                          Session = s,
                          PersonId = a.PersonId,
                          Email = a.Email,
                          EmailVerified = DbContext.Set<VerifiedContact>().Any(c =>
                              c.PersonId == a.PersonId && c.Kind == ContactKind.Email && c.Value == a.Email && c.VerifiedAt != null)
                      }).FirstOrDefaultAsync();
    }

    public Task TouchAsync(Guid sessionId, DateTime idleExpiresAt)
    {
        var now = DateTime.UtcNow;
        return DbContext.Set<AuthSession>().Where(s => s.Id == sessionId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, now).SetProperty(s => s.IdleExpiresAt, idleExpiresAt));
    }

    public Task RevokeAsync(Guid sessionId)
    {
        var now = DateTime.UtcNow;
        return DbContext.Set<AuthSession>().Where(s => s.Id == sessionId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now).SetProperty(s => s.DateModified, now));
    }

    public Task MarkMfaVerifiedAsync(Guid sessionId)
    {
        var now = DateTime.UtcNow;
        return DbContext.Set<AuthSession>().Where(s => s.Id == sessionId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.MfaVerifiedAt, now).SetProperty(s => s.DateModified, now));
    }
}

public class MfaFactorDao(EmsDbContext dbContext, IHttpContextAccessor httpContextAccessor, IAuditEventPublisher auditEventPublisher)
    : BaseDao<EmsDbContext, MfaFactor>(dbContext, httpContextAccessor, auditEventPublisher), IMfaFactorDao
{
    public Task<MfaFactor?> RetrieveLatestAsync(Guid accountId)
        => Query().Where(f => f.AccountId == accountId)
            .OrderByDescending(f => f.ConfirmedAt != null).ThenByDescending(f => f.DateCreated)
            .FirstOrDefaultAsync();

    public Task ReplacePendingAsync(MfaFactor factor)
        => InTransactionAsync(async () =>
        {
            await DbContext.Set<MfaFactor>().Where(f => f.AccountId == factor.AccountId && f.ConfirmedAt == null).ExecuteDeleteAsync();
            await InsertAsync(factor);
        });

    public Task<bool> HasConfirmedAsync(Guid accountId) => Query().AnyAsync(f => f.AccountId == accountId && f.ConfirmedAt != null);

    public Task ConfirmAsync(Guid factorId)
    {
        var now = DateTime.UtcNow;
        return DbContext.Set<MfaFactor>().Where(f => f.Id == factorId)
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.ConfirmedAt, now).SetProperty(f => f.DateModified, now));
    }
}
