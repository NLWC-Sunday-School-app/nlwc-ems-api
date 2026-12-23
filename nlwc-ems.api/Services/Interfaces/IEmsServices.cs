using nlwc.ems.Core.Models;
using nlwc.ems.Dtos;

namespace nlwc.ems.Services.Interfaces;

// ---- Identity ----

/// <summary>Who is calling, resolved from the session cookie. <see cref="Permissions"/> are the expanded
/// <c>resource:level[@editionId]</c> codes from the account's active grants.</summary>
public record SessionPrincipal(Guid SessionId, Guid AccountId, Guid PersonId, Surface Surface, bool MfaVerified, bool EmailVerified,
    IReadOnlyList<string> Permissions);

public interface IAccountService : IBaseService<Account>
{
    /// <summary>Always completes the same way, so sign-up cannot reveal whether an email already has an account.</summary>
    Task SignUpAsync(SignUpRequest request);

    Task VerifyEmailAsync(string token);

    /// <summary>Checks the credentials and opens a session. Throws <see cref="UnauthorizedException"/> with the same
    /// message for an unknown email and a wrong password.</summary>
    Task<(string Token, SessionPrincipal Principal)> LogInAsync(string email, string password, Surface surface);
}

public interface ISessionService : IBaseService<AuthSession>
{
    Task<(string Token, SessionPrincipal Principal)> CreateAsync(Guid accountId, Surface surface);

    /// <summary>The live session for a cookie token, with the caller's permissions. Slides the idle timeout. Null when
    /// the token is unknown, revoked or expired.</summary>
    Task<SessionPrincipal?> ResolveAsync(string token);

    Task LogOutAsync(Guid sessionId);
    Task MarkMfaVerifiedAsync(Guid sessionId);
}

public interface IMfaService : IBaseService<MfaFactor>
{
    /// <summary>Starts (or restarts) TOTP enrolment and returns the <c>otpauth://</c> URI for the authenticator app.</summary>
    /// <summary>Refused with <c>mfa_already_enrolled</c> once a factor is confirmed: replacing it would let a hijacked session
    /// take over the second factor. A lost device is reset by an administrator.</summary>
    Task<string> EnrollAsync(Guid accountId);

    Task<bool> IsEnrolledAsync(Guid accountId);

    /// <summary>Confirms a pending factor, or step-up verifies an existing one, and marks the session MFA-verified.</summary>
    Task VerifyAsync(Guid accountId, Guid sessionId, string code);
}

// ---- Access and audit ----

public interface IRoleService : IBaseService<Role>
{
    Task<Role?> RetrieveByKeyAsync(string key);
}

/// <summary>The list of every sign-in account, for staff.</summary>
public interface IStaffAccountService
{
    Task<PagerEntity<StaffAccountDto>> SearchAsync(string? text, bool staffOnly, int page, int max);

    /// <summary>Throws <see cref="NotFoundException"/> for an unknown account.</summary>
    Task<StaffAccountDetailDto> GetDetailAsync(Guid accountId);
}

public interface IRoleGrantService : IBaseService<RoleGrant>
{
    /// <summary>The expanded permission codes for an account's active grants: <c>health:full</c> yields <c>health:full</c>,
    /// <c>health:view</c> and <c>health:flags</c>; an edition-scoped grant yields <c>code@editionId</c>.</summary>
    Task<IReadOnlyList<string>> GetPermissionCodesAsync(Guid accountId);

    Task<RoleGrant> GrantAsync(Guid actorAccountId, GrantRoleRequest request);
    Task RevokeAsync(Guid actorAccountId, Guid grantId, string reason);

    /// <summary>Grants <paramref name="roleKey"/> church-wide if the account has never held any role. Returns whether it did.</summary>
    Task<bool> GrantIfNeverGrantedAsync(Guid accountId, string roleKey);

    /// <summary>Finds an account by exact email so a grant can name it. Null when there is none.</summary>
    Task<StaffLookupDto?> LookupAsync(string email);
}

public interface IAuditService
{
    Task<PagerEntity<AuditEvent>> RetrievePagedAsync(int page, int max, string? action);
    Task<long?> VerifyChainAsync();
}

// ---- People ----

public interface IProfileService : IBaseService<Person>
{
    Task<ProfileDto> GetAsync(Guid accountId, Guid personId, bool emailVerified);
    Task UpdateAsync(Guid accountId, Guid personId, UpdateProfileRequest request);
}

public interface IDependantService : IBaseService<GuardianAuthorization>
{
    Task<IReadOnlyList<DependantDto>> ListAsync(Guid guardianPersonId);
    Task<Guid> AddAsync(Guid guardianPersonId, AddDependantRequest request);
    Task UpdateAsync(Guid guardianPersonId, Guid dependantPersonId, UpdateDependantRequest request);
    Task RemoveAsync(Guid guardianPersonId, Guid dependantPersonId, string reason);
}

public interface ICollectorService : IBaseService<AuthorizedCollector>
{
    Task<IReadOnlyList<CollectorDto>> ListAsync(Guid guardianPersonId, Guid childPersonId);
    Task<Guid> AddAsync(Guid guardianPersonId, Guid childPersonId, AddCollectorRequest request);
    Task RemoveAsync(Guid guardianPersonId, Guid childPersonId, Guid collectorId);
}

public interface IEmergencyContactService : IBaseService<EmergencyContact>
{
    /// <summary>The family's contacts. A family is the account holder and everyone they are guardian of, so these apply to every child.</summary>
    Task<IReadOnlyList<EmergencyContactDto>> ListAsync(Guid holderPersonId);

    Task<EmergencyContactDto> AddAsync(Guid holderPersonId, EmergencyContactRequest request);

    Task<EmergencyContactDto> UpdateAsync(Guid holderPersonId, Guid contactId, EmergencyContactRequest request);

    Task RemoveAsync(Guid holderPersonId, Guid contactId);
}

// ---- Catalog and pricing ----

public interface IEditionService : IBaseService<EventEdition>
{
    /// <summary>Validates and creates an edition from a template, with its venue, days, every capability switched off,
    /// and its reference counter.</summary>
    Task<ServiceResponse<EventEdition>> CreateAsync(EventEdition edition, CreateEditionRequest request);

    /// <summary>Applies the editable details (web address, dates, venue and their days) of an update onto the edition.</summary>
    Task ApplyDetailsAsync(EventEdition edition, UpdateEditionRequest request);

    Task<IReadOnlyList<PublicEditionDto>> ListPublicAsync();
    Task<PublicEditionDto?> GetPublicAsync(string slug);

    /// <summary>Programmes with no public edition yet. Names only: dates and prices appear once an edition is public.</summary>
    Task<IReadOnlyList<ComingSoonEventDto>> ListComingSoonAsync();

    /// <summary>The editions a staff member can work in: all of them with a church-wide grant, otherwise those named by an
    /// edition-scoped grant (<paramref name="scopedEditionIds"/>).</summary>
    Task<IReadOnlyList<EditionSummaryDto>> ListForStaffAsync(bool churchWide, IReadOnlyCollection<Guid> scopedEditionIds);

    Task SetCapabilityAsync(Guid editionId, Capability capability, bool enabled, string? reason);
    Task TransitionAsync(Guid editionId, EditionStage to, string reason);
}

public interface IRatePlanService : IBaseService<RatePlan>
{
    /// <summary>"free" only from an explicit published <c>Free</c> rule set; "pending" when nothing is published.</summary>
    Task<PriceState> GetPriceStateAsync(Guid editionId);

    Task<IReadOnlyList<RateVersionDto>> ListVersionsAsync(Guid editionId);
    Task<Guid> DraftAsync(Guid actorAccountId, Guid editionId, string? note, IReadOnlyList<RateRuleInput> rules);
    Task ApproveAsync(Guid actorAccountId, Guid editionId, Guid versionId, string? note);
    Task PublishAsync(Guid actorAccountId, Guid editionId, Guid versionId, string? note);
}

// ---- Registration ----

/// <summary>Owner-scoped: <c>callerPersonId</c> must be the registrant (or the person themself). Anything else answers 404.</summary>
public interface IRegistrationService : IBaseService<Registration>
{
    Task<IReadOnlyList<RegistrationDto>> ListAsync(Guid callerPersonId);
    Task<RegistrationDto> GetAsync(Guid callerPersonId, Guid registrationId);
    Task<RegistrationDto> CreateAsync(Guid callerPersonId, CreateRegistrationRequest request);
    Task SaveDraftAsync(Guid callerPersonId, Guid registrationId, SaveDraftRequest request);
    Task<ReviewDto> ReviewAsync(Guid callerPersonId, Guid registrationId);
    Task<ReviewDto> SubmitAsync(Guid callerPersonId, Guid registrationId);

    /// <summary>Submits each registration in turn, then sends one confirmation email that lists every child registered for the edition.</summary>
    Task<IReadOnlyList<SubmitOutcomeDto>> SubmitManyAsync(Guid callerPersonId, IReadOnlyList<Guid> registrationIds);
    Task CancelAsync(Guid callerPersonId, Guid registrationId, string reason);

    /// <summary>The registration desk: the same rules as <see cref="CreateAsync"/> with <paramref name="registrantPersonId"/> as the
    /// registrant, except the registration window, which the desk checks itself. The staff member is recorded as an actor.</summary>
    Task<RegistrationDto> CreateAtDeskAsync(Guid staffPersonId, Guid registrantPersonId, CreateRegistrationRequest request);

    /// <summary>Submits a desk registration without sending email; the history records the staff member.</summary>
    Task<ReviewDto> SubmitAtDeskAsync(Guid staffPersonId, Guid registrantPersonId, Guid registrationId);
}

public interface IConsentService : IBaseService<ConsentRecord>
{
    Task<IReadOnlyList<ConsentDto>> ListAsync(Guid callerPersonId, Guid registrationId);

    /// <summary>Appends a new answer (consents are never edited in place).
    /// <paramref name="capturedVia"/> is set when staff record the answer at the registration desk.</summary>
    Task<ConsentDto> RecordAsync(Guid callerPersonId, Guid registrationId, ConsentKind kind, bool accepted, ConsentCapture? capturedVia = null);
}

public interface IHealthService : IBaseService<HealthDisclosure>
{
    Task<HealthDto?> GetAsync(Guid callerPersonId, Guid registrationId);
    Task SetAsync(Guid callerPersonId, Guid registrationId, HealthRequest request);
}

/// <summary>Staff views of registrations. The controller checks permissions against the registration's edition.</summary>
public interface IStaffRegistrationService : IBaseService<Registration>
{
    Task<PagerEntity<StaffRegistrationDto>> ListAsync(Guid editionId, StaffRegistrationFilter filter, int page, int max, bool includeHealthFlags);

    Task<StaffDashboardDto> GetDashboardAsync(Guid editionId);

    /// <summary>The whole filtered list as CSV (no health content; flags only when allowed). Cells that start like a formula are neutralised.</summary>
    Task<string> ExportCsvAsync(Guid editionId, StaffRegistrationFilter filter, bool includeHealthFlags, string reason);

    /// <summary>Everything staff need to understand one registration, without health answers or phone numbers.</summary>
    Task<StaffRegistrationDetailDto> GetDetailAsync(Guid registrationId, bool includeHealthFlags);

    /// <summary>Cancels on staff's behalf: the reason is kept in the history and the audit log.</summary>
    Task CancelAsync(Guid staffPersonId, Guid registrationId, string reason);

    /// <summary>Moves a live registration between walk-in and camp, keeping its reference. Moving to camp checks the camp age range and
    /// capacity, needs the child not to be checked in as a walk-in today, approves the camp place at once and emails the family.
    /// Moving a camper to walk-in needs them not to be at camp. The reason is audited.</summary>
    Task<ChangeModeResultDto> ChangeModeAsync(Guid staffPersonId, Guid registrationId, ParticipationMode to, string reason);

    /// <summary>Sends the parent or guardian the confirmation email again. Audited; fails loudly with the reason when it cannot be sent.</summary>
    Task<string> ResendConfirmationAsync(Guid staffPersonId, Guid registrationId, string reason);

    /// <summary>The edition a registration belongs to, or 404.</summary>
    Task<Guid> GetEditionIdAsync(Guid registrationId);

    /// <summary>Writes the access-log row first, then returns the decrypted answers (null when none were given).</summary>
    Task<HealthDto?> RevealHealthAsync(Guid actorAccountId, Guid registrationId, string reason);
}

/// <summary>Emails the parent or guardian once a child's registration is in. It never throws: a missing or failed email must not undo a registration.</summary>
public interface IRegistrationNotifier
{
    Task NotifyRegisteredAsync(Guid guardianPersonId, Guid registrationId);

    /// <summary>Sends the confirmation and says what happened. Unlike <see cref="NotifyRegisteredAsync"/> it reports failure to the caller.</summary>
    Task<ConfirmationSendResult> SendConfirmationAsync(Guid guardianPersonId, Guid registrationId);

    /// <summary>Emails the parent or guardian that a camp request was approved. Never throws: a failed email must not undo the decision.</summary>
    Task<ConfirmationSendResult> NotifyCampApprovedAsync(Guid registrationId);
}

public record ConfirmationSendResult(bool Sent, string Message);

/// <summary>The on-site registration desk. The controller checks permissions against the edition.</summary>
public interface IDeskService
{
    /// <summary>The adult, their dependants and emergency contacts, with any live registration each already has for the edition.</summary>
    Task<DeskFamilyDto> GetFamilyAsync(Guid editionId, Guid personId);

    /// <summary>Registers the party in one transaction, then sends the confirmation email (never failing the registration over it).</summary>
    Task<DeskRegistrationResultDto> RegisterAsync(Guid staffPersonId, DeskRegistrationRequest request);
}

public interface IStaffPeopleService : IBaseService<PersonRelationship>
{
    Task<PagerEntity<StaffPersonSummaryDto>> SearchAsync(string? text, int page, int max);
    /// <summary>Contact details (email, phone) are included only with <paramref name="includeContacts"/>, for staff who may correct them.</summary>
    Task<StaffPersonDetailDto> GetDetailAsync(Guid personId, bool includeContacts = false);
    Task<IReadOnlyList<DuplicatePairDto>> GetDuplicatesAsync();

    /// <summary>"These are different people": the pair is not offered again. The reason is audited.</summary>
    Task DismissDuplicateAsync(Guid staffPersonId, Guid personAId, Guid personBId, string reason);

    /// <summary>"These are the same person": moves everything the merged record owns onto the survivor, in one transaction, and
    /// leaves the merged record inactive as a pointer. Refused (see <see cref="Implementations.PersonRules.CheckMerge"/>) when anything
    /// would be lost or the records look like different people. The reason and the rows moved are audited.</summary>
    Task<MergePeopleResultDto> MergeAsync(Guid staffPersonId, Guid survivorId, Guid mergedId, string reason);

    /// <summary>Both must be adults and unmarried in our records; the link goes both ways.</summary>
    Task PairSpousesAsync(Guid staffPersonId, Guid personId, Guid spouseId, string reason);

    Task UnpairSpousesAsync(Guid staffPersonId, Guid personId, string reason);

    /// <summary>Staff correct someone's profile: names, date of birth, gender, email and phone, with a reason that is audited. For someone
    /// with an account the email is their sign-in name: it can be changed but not removed, both addresses are told, and for a person
    /// holding a staff role only a caller who can manage staff (<paramref name="canChangeStaffEmail"/>) may change it.</summary>
    Task<StaffUpdatePersonResultDto> UpdateAsync(Guid staffPersonId, Guid personId, StaffUpdatePersonRequest request, bool canChangeStaffEmail);
}

public interface ICampReviewService : IBaseService<CampDecision>
{
    /// <summary><paramref name="text"/> narrows the list to campers whose name, reference or parent's name matches. Count is of the matches;
    /// Approved is always the whole camp, so the places left stay right while searching.</summary>
    Task<CampQueueDto> GetQueueAsync(Guid editionId, bool includeHealthFlags, int page, int max, string? text = null);

    /// <summary>A human decision. Approval needs a camp capacity and room in it. Returns what happened to the approval email,
    /// or null when none was due (not an approval, or the request was already approved).</summary>
    Task<string?> DecideAsync(Guid staffPersonId, Guid registrationId, CampDecisionKind decision, string reason);

    /// <summary>One decision for many requests of an edition, all or nothing: every request must be in the edition's camp queue, and
    /// approving must fit the places left. Requests that already hold this decision are left as they are.</summary>
    Task<CampBulkDecisionResultDto> DecideManyAsync(Guid staffPersonId, Guid editionId, IReadOnlyCollection<Guid> registrationIds, CampDecisionKind decision, string reason);

    /// <summary>Sends the camp approval email again for requests that are approved now, for when the first one did not arrive or
    /// did not go (the email service down or not configured). Others are counted, not emailed. Each attempt is audited with the reason.
    /// Refused with <c>camp_not_reviewable</c> when a request is not in the edition's camp queue at all.</summary>
    Task<CampResendResultDto> ResendApprovalEmailsAsync(Guid staffPersonId, Guid editionId, IReadOnlyCollection<Guid> registrationIds, string reason);
}

/// <summary>Child check-in and check-out at the gate, from the admin console. Walk-in children are checked in and out every event
/// day; campers arrive once and depart once. The controller checks permissions against the edition.</summary>
public interface ICustodyService
{
    Task<Guid> GetEditionIdAsync(Guid registrationId);

    /// <summary>The children expected on <paramref name="day"/> (default today), filtered by name or reference.</summary>
    Task<CheckinRosterDto> GetRosterAsync(Guid editionId, DateOnly? day, string? text);

    /// <summary>One child with the adults who may collect them. Logged as a read of the collector list.</summary>
    Task<CheckinChildDto> GetChildAsync(Guid actorAccountId, Guid registrationId, DateOnly? day);

    /// <summary>Checks a walk-in child in for today, or records a camper's arrival, then emails the parent.</summary>
    Task<CustodyActionResultDto> CheckInAsync(Guid staffPersonId, Guid registrationId, CheckInRequest request);

    /// <summary>Releases the child to a listed adult whose identity the officer checked, or, when
    /// <paramref name="canReleaseUnlisted"/>, to an unlisted adult with a reason. Then emails the parent.</summary>
    Task<CustodyActionResultDto> CheckOutAsync(Guid staffPersonId, Guid registrationId, CheckOutRequest request, bool canReleaseUnlisted);

    /// <summary>Undoes the latest step: the checkout if there is one, else the check-in. Audited with the values it removed.</summary>
    Task<CheckinRowDto> ReverseAsync(Guid staffPersonId, Guid registrationId, ReverseCustodyRequest request);

    Task<CheckinSummaryDto> GetSummaryAsync(Guid editionId, DateOnly? day);

    /// <summary>Every check-in of the edition, day by day, with gender and age but no names.</summary>
    Task<CheckinTrendsDto> GetTrendsAsync(Guid editionId);

    /// <summary>The approved campers of one camp room (side and age range), each with where they were at the end of
    /// <paramref name="at"/>, or now.</summary>
    Task<CampRoomListDto> GetRoomAsync(Guid editionId, Gender gender, int room, DateOnly? at, bool includeHealthFlags);

    /// <summary>The same list as CSV. Audited with the reason.</summary>
    Task<string> ExportRoomAsync(Guid editionId, Gender gender, int room, DateOnly? at, bool inRoomOnly, bool includeHealthFlags, string reason);

    /// <summary>The "not yet collected" list of <see cref="GetSummaryAsync"/> as CSV, narrowed like the console's filters. Audited with the reason.</summary>
    Task<string> ExportOnSiteAsync(Guid editionId, DateOnly? day, ParticipationMode? mode, CustodyStatus? status, string? q, bool includeHealthFlags, string reason);
}
