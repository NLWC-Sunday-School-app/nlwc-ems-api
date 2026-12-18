using System.Text.Json;
using nlwc.ems.Core.Models;
using nlwc.ems.Core.Security;
using nlwc.ems.Dtos;

namespace nlwc.ems.Services.Implementations;

public class RoleService(IRoleDao roleDao) : BaseService<Role>(roleDao), IRoleService
{
    public Task<Role?> RetrieveByKeyAsync(string key) => roleDao.RetrieveByKeyAsync(key);
}

public class RoleGrantService(IRoleGrantDao grantDao, IRoleDao roleDao, IAccountDao accountDao, IAuditEventPublisher auditPublisher)
    : BaseService<RoleGrant>(grantDao), IRoleGrantService
{
    public async Task<IReadOnlyList<string>> GetPermissionCodesAsync(Guid accountId)
    {
        var grants = await grantDao.RetrieveActiveForAccountAsync(accountId);
        return grants
            .SelectMany(g => (g.Role?.Permissions ?? [])
                .SelectMany(p => EmsPermissions.Expand(p.Resource, p.Level))
                .Select(code => g.EditionId is { } edition ? $"{code}@{edition}" : code))
            .Distinct()
            .ToList();
    }

    public async Task<StaffLookupDto?> LookupAsync(string email)
    {
        if (await accountDao.RetrieveWithPersonByEmailAsync(email.Trim()) is not { } found) return null;
        return new StaffLookupDto { AccountId = found.Account.Id, Email = found.Account.Email, GivenName = found.Person.GivenName, FamilyName = found.Person.FamilyName };
    }

    public async Task<RoleGrant> GrantAsync(Guid actorAccountId, GrantRoleRequest request)
    {
        if (request.ExpiresAt is { } expires && expires <= DateTime.UtcNow)
            throw new ValidationException(["The expiry must be in the future."]);

        var role = await roleDao.RetrieveByKeyAsync(request.Role) ?? throw new ValidationException(["Unknown role."], "unknown_role");
        return await InsertOrThrowAsync(new RoleGrant
        {
            Id = Guid.NewGuid(), AccountId = request.AccountId!.Value, RoleId = role.Id, EditionId = request.EditionId,
            GrantedBy = actorAccountId, Reason = request.Reason.Trim(), ExpiresAt = request.ExpiresAt
        });
    }

    public async Task<bool> GrantIfNeverGrantedAsync(Guid accountId, string roleKey)
    {
        if (await grantDao.HasAnyForAccountAsync(accountId)) return false;
        var role = await roleDao.RetrieveByKeyAsync(roleKey) ?? throw new InvalidOperationException($"Security:DefaultAdminRole names an unknown role '{roleKey}'.");
        // No person granted this, so the account stands as its own granter; the reason says why. Audited like any insert.
        await InsertOrThrowAsync(new RoleGrant
        {
            Id = Guid.NewGuid(), AccountId = accountId, RoleId = role.Id, GrantedBy = accountId, Reason = "Automatic: first sign-in to the admin console"
        });
        return true;
    }

    public async Task RevokeAsync(Guid actorAccountId, Guid grantId, string reason)
    {
        if (!await grantDao.RevokeAsync(grantId)) throw new NotFoundException("Grant not found, or already revoked.");

        // The generic update is audited by the DAO; this adds the reason a person gave.
        await auditPublisher.PublishAsync(new EntityAuditEvent
        {
            EntityType = nameof(RoleGrant), RecordId = grantId.ToString(), Action = "role.revoked", Reason = reason, UserId = actorAccountId.ToString()
        });
    }
}

public class StaffAccountService(IAccountDao accountDao) : IStaffAccountService
{
    private static StaffAccountDto ToDto(StaffAccountRow r, DateTime now) => new()
    {
        AccountId = r.AccountId, PersonId = r.PersonId, Email = r.Email, GivenName = r.GivenName, FamilyName = r.FamilyName,
        Status = r.Status, Locked = r.LockedUntil > now, LockedUntil = r.LockedUntil > now ? r.LockedUntil : null,
        HasPassword = r.HasPassword, HasGoogle = r.HasGoogle, EmailVerified = r.EmailVerified, MfaEnabled = r.MfaEnabled,
        DateCreated = r.DateCreated, LastSeenAt = r.LastSeenAt, Roles = r.Roles
    };

    public async Task<PagerEntity<StaffAccountDto>> SearchAsync(string? text, bool staffOnly, int page, int max)
    {
        var rows = await accountDao.SearchAsync(text, staffOnly, page, max);
        var now = DateTime.UtcNow;
        return new PagerEntity<StaffAccountDto> { Page = rows.Page, Max = rows.Max, Count = rows.Count, Data = rows.Data.Select(r => ToDto(r, now)).ToList() };
    }

    public async Task<StaffAccountDetailDto> GetDetailAsync(Guid accountId)
    {
        var d = await accountDao.RetrieveStaffDetailAsync(accountId) ?? throw new NotFoundException("Account not found.");
        var now = DateTime.UtcNow;
        return new StaffAccountDetailDto
        {
            Account = ToDto(d.Summary, now),
            MiddleName = d.Person.MiddleName, DateOfBirth = d.Person.DateOfBirth, Gender = d.Person.Gender, MaritalStatus = d.Person.MaritalStatus,
            City = d.Person.City, Country = d.Person.Country, FailedLogins = d.FailedLogins, MfaConfirmedAt = d.MfaConfirmedAt,
            Contacts = d.Contacts.Select(c => new StaffAccountContactDto { Kind = c.Kind, Value = c.Value, VerifiedAt = c.VerifiedAt }).ToList(),
            Grants = d.Grants.Select(g => new StaffAccountGrantDto
            {
                Id = g.Id, Role = g.Role, EditionName = g.EditionName, Reason = g.Reason, GrantedByEmail = g.GrantedByEmail,
                GrantedAt = g.GrantedAt, ExpiresAt = g.ExpiresAt, RevokedAt = g.RevokedAt
            }).ToList(),
            Sessions = d.Sessions.Select(s =>
            {
                // A session ends when revoked, or at whichever expiry comes first.
                var expiry = s.IdleExpiresAt < s.AbsoluteExpiresAt ? s.IdleExpiresAt : s.AbsoluteExpiresAt;
                var ended = s.RevokedAt ?? (expiry <= now ? expiry : null);
                return new StaffAccountSessionDto { Surface = s.Surface, StartedAt = s.StartedAt, LastSeenAt = s.LastSeenAt, EndedAt = ended, Active = ended is null, MfaVerified = s.MfaVerified };
            }).ToList()
        };
    }
}

public class AuditService(IAuditEventDao auditDao) : IAuditService
{
    public Task<PagerEntity<AuditEvent>> RetrievePagedAsync(int page, int max, string? action) => auditDao.RetrievePagedAsync(page, max, action);

    public Task<long?> VerifyChainAsync() => auditDao.VerifyChainAsync();
}

/// <summary>
/// Writes audit events into the hash-chained <c>audit_events</c> table. Per the <see cref="IAuditEventPublisher"/>
/// contract it never throws into the caller, so a missing audit row cannot fail a save; the failure is logged loudly.
/// </summary>
public class DbAuditEventPublisher(IAuditEventDao auditDao, ILogger<DbAuditEventPublisher> logger) : IAuditEventPublisher
{
    public async Task PublishAsync(EntityAuditEvent e)
    {
        try
        {
            await auditDao.AppendAsync(new AuditEvent
            {
                Id = Guid.CreateVersion7(),
                ActorAccountId = Guid.TryParse(e.UserId, out var actor) ? actor : null,
                Action = e.Action,
                EntityType = e.EntityType,
                RecordId = e.RecordId,
                DisplayName = e.DisplayName,
                EditionId = e.EditionId,
                Reason = e.Reason,
                Detail = JsonSerializer.Serialize(new { oldValues = e.OldValues, newValues = e.NewValues, detail = e.Detail, ip = e.IpAddress })
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not write audit event {Action} for {EntityType} {RecordId}", e.Action, e.EntityType, e.RecordId);
        }
    }
}
