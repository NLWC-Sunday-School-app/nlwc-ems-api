using nlwc.ems.Core.Models;

namespace nlwc.ems.Data;

// ---- Identity ----
public interface IPersonDao : IBaseDao<Person>;

public record AccountWithPerson(Account Account, Person Person);

/// <summary>One sign-in account for the staff list: who it is, how it signs in, and the roles it holds now.</summary>
public class StaffAccountRow
{
    public Guid AccountId { get; set; }
    public Guid PersonId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public BaseStatus Status { get; set; }
    public DateTime DateCreated { get; set; }
    public bool HasPassword { get; set; }
    public bool HasGoogle { get; set; }
    public bool EmailVerified { get; set; }
    public bool MfaEnabled { get; set; }
    public DateTime? LockedUntil { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public List<string> Roles { get; set; } = [];
}

public class StaffAccountContactRow { public ContactKind Kind { get; set; } public string Value { get; set; } = string.Empty; public DateTime? VerifiedAt { get; set; } }

public class StaffAccountGrantRow
{
    public Guid Id { get; set; }
    public string Role { get; set; } = string.Empty;
    public string? EditionName { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? GrantedByEmail { get; set; }
    public DateTime GrantedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

public class StaffAccountSessionRow
{
    public Surface Surface { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime LastSeenAt { get; set; }
    public DateTime IdleExpiresAt { get; set; }
    public DateTime AbsoluteExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public bool MfaVerified { get; set; }
}

public class StaffAccountDetailRow
{
    public StaffAccountRow Summary { get; set; } = null!;
    public Person Person { get; set; } = null!;
    public int FailedLogins { get; set; }
    public DateTime? MfaConfirmedAt { get; set; }
    public List<StaffAccountContactRow> Contacts { get; set; } = [];
    public List<StaffAccountGrantRow> Grants { get; set; } = [];
    public List<StaffAccountSessionRow> Sessions { get; set; } = [];
}

public interface IAccountDao : IBaseDao<Account>
{
    Task<Account?> RetrieveByEmailAsync(string email);

    /// <summary>The sign-in account that belongs to a person, or null (a dependant has none).</summary>
    Task<Account?> RetrieveByPersonIdAsync(Guid personId);
    Task<bool> EmailExistsAsync(string email);

    /// <summary>The account with its person's name, for staff pickers.</summary>
    Task<AccountWithPerson?> RetrieveWithPersonByEmailAsync(string email);

    /// <summary>Every account, newest first, matched on name or email. <paramref name="staffOnly"/> keeps those with an active role grant.</summary>
    Task<PagerEntity<StaffAccountRow>> SearchAsync(string? text, bool staffOnly, int page, int max);

    /// <summary>One account in full for staff: profile, contacts, every grant (past ones too) and its ten latest sessions. Null if unknown.</summary>
    Task<StaffAccountDetailRow?> RetrieveStaffDetailAsync(Guid accountId);

    /// <summary>The person, their account, the unverified email contact and its verification token, in one transaction.</summary>
    Task InsertWithPersonAsync(Person person, Account account, VerifiedContact contact, EmailVerification verification);

    /// <summary>Atomic <c>failed_logins + 1</c>; once it reaches <paramref name="maxFailures"/> the account is locked until
    /// <paramref name="lockUntil"/>. Set-based so concurrent bad guesses cannot undercount.</summary>
    Task RegisterFailedLoginAsync(Guid accountId, int maxFailures, DateTime lockUntil);

    Task ResetFailedLoginsAsync(Guid accountId);

    Task<Account?> RetrieveByGoogleSubAsync(string sub);

    /// <summary>True once the account's own email address has been confirmed (by link or by Google).</summary>
    Task<bool> HasVerifiedEmailAsync(Guid accountId);

    /// <summary>Sets the Google subject on an account that has none. False if it already has one or the subject is taken.</summary>
    Task<bool> LinkGoogleAsync(Guid accountId, string sub);

    /// <summary>A Google-only account: the person, the account without a password, and its already-verified email contact.</summary>
    Task InsertGoogleAccountAsync(Person person, Account account, VerifiedContact verifiedContact);
}

/// <summary>Email and phone contacts. A (kind, value) pair belongs to at most one person.</summary>
public interface IVerifiedContactDao : IBaseDao<VerifiedContact>
{
    Task<bool> ExistsAsync(ContactKind kind, string value);

    /// <summary>The person's email contact, verified or not, or null.</summary>
    Task<VerifiedContact?> RetrieveEmailAsync(Guid personId);

    /// <summary>The person's phone contact, verified or not, or null.</summary>
    Task<VerifiedContact?> RetrievePhoneAsync(Guid personId);

    /// <summary>True when someone other than <paramref name="personId"/> holds this contact.</summary>
    Task<bool> HeldByAnotherAsync(ContactKind kind, string value, Guid personId);
}

/// <summary>Runs work that spans several DAOs as one transaction. DAOs that open their own transaction join it.</summary>
public interface IUnitOfWork
{
    Task<T> RunAsync<T>(Func<Task<T>> work);
}

public interface IEmailVerificationDao : IBaseDao<EmailVerification>
{
    /// <summary>Uses the token once: marks it used and the account's email contact verified, in one transaction.
    /// False when the token is unknown, already used or expired.</summary>
    Task<bool> ConsumeAsync(string tokenHash);
}

public class ResolvedSession
{
    public AuthSession Session { get; set; } = null!;
    public Guid PersonId { get; set; }
    public string Email { get; set; } = string.Empty;
    public bool EmailVerified { get; set; }
}

public interface IAuthSessionDao : IBaseDao<AuthSession>
{
    /// <summary>The live session for a token hash (not revoked, inside both timeouts), with its person and email state.
    /// Null when there is none.</summary>
    Task<ResolvedSession?> RetrieveActiveAsync(string tokenHash);

    /// <summary>Slides the idle timeout forward.</summary>
    Task TouchAsync(Guid sessionId, DateTime idleExpiresAt);

    Task RevokeAsync(Guid sessionId);
    Task MarkMfaVerifiedAsync(Guid sessionId);
}

public interface IMfaFactorDao : IBaseDao<MfaFactor>
{
    /// <summary>The confirmed factor if any, else the newest pending one.</summary>
    Task<MfaFactor?> RetrieveLatestAsync(Guid accountId);

    /// <summary>Discards any unconfirmed factor and stores <paramref name="factor"/>, in one transaction.</summary>
    Task ReplacePendingAsync(MfaFactor factor);

    Task ConfirmAsync(Guid factorId);

    Task<bool> HasConfirmedAsync(Guid accountId);
}

// ---- Access and audit ----
public interface IRoleDao : IBaseDao<Role>
{
    Task<Role?> RetrieveByKeyAsync(string key);
}

public interface IRoleGrantDao : IBaseDao<RoleGrant>
{
    /// <summary>Grants that are neither revoked nor expired, with their role and its permissions.</summary>
    Task<List<RoleGrant>> RetrieveActiveForAccountAsync(Guid accountId);

    /// <summary>True when an active grant existed and is now revoked.</summary>
    Task<bool> RevokeAsync(Guid grantId);

    /// <summary>True when the account holds, or ever held, any grant (revoked and expired ones count).</summary>
    Task<bool> HasAnyForAccountAsync(Guid accountId);
}

public interface IAuditEventDao
{
    /// <summary>Appends one row, chained to the previous row's hash under an advisory lock so the chain stays linear.</summary>
    Task AppendAsync(AuditEvent auditEvent);

    Task<PagerEntity<AuditEvent>> RetrievePagedAsync(int page, int max, string? action);

    /// <summary>Recomputes the chain. The seq of the first broken row, or null when intact.</summary>
    Task<long?> VerifyChainAsync();
}

// ---- Family ----
public class DependantRow
{
    public Guid PersonId { get; set; }
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public DateOnly? DateOfBirth { get; set; }
    public Gender? Gender { get; set; }
    public string Relationship { get; set; } = string.Empty;
}

public interface IGuardianAuthorizationDao : IBaseDao<GuardianAuthorization>
{
    Task<GuardianAuthorization?> RetrieveActiveAsync(Guid guardianPersonId, Guid dependantPersonId);
    Task<List<DependantRow>> RetrieveDependantsAsync(Guid guardianPersonId);

    /// <summary>The dependant, the guardian's authority over them and the relationship row, in one transaction.</summary>
    Task InsertDependantAsync(Person dependant, GuardianAuthorization authorization, PersonRelationship relationship);

    /// <summary>The child's current guardians (authority not revoked), oldest first.</summary>
    Task<List<GuardianRow>> RetrieveGuardiansAsync(Guid dependantPersonId);
}

public class GuardianRow
{
    public Guid PersonId { get; set; }
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public string Relationship { get; set; } = string.Empty;
}

public interface IAuthorizedCollectorDao : IBaseDao<AuthorizedCollector>
{
    Task<List<AuthorizedCollector>> RetrieveForChildAsync(Guid childPersonId);
}

public interface IEmergencyContactDao : IBaseDao<EmergencyContact>
{
    /// <summary>Every contact the family of this account holder has named, oldest first.</summary>
    Task<List<EmergencyContact>> RetrieveForFamilyAsync(Guid holderPersonId);

    Task<int> CountForFamilyAsync(Guid holderPersonId);

    Task DeleteAsync(Guid holderPersonId, Guid contactId);
}

// ---- Catalog and pricing ----
public interface IEditionDao : IBaseDao<EventEdition>
{
    Task<List<EventEdition>> RetrievePublicAsync();
    Task<EventEdition?> RetrievePublicBySlugAsync(string slug);
    Task<EventTemplate?> RetrieveTemplateByCodeAsync(string code);

    /// <summary>The code of the programme the edition belongs to (<c>BB</c>, <c>SS</c>, <c>CP</c>), or null.</summary>
    Task<string?> RetrieveTemplateCodeAsync(Guid editionId);

    /// <summary>Templates that have no public edition yet, so the portal can list them as "coming soon".</summary>
    Task<List<EventTemplate>> RetrieveTemplatesWithoutPublicEditionAsync();
    Task<bool> SlugOrCodeExistsAsync(string slug, string code);
    Task<bool> SlugTakenByOtherAsync(string slug, Guid editionId);

    /// <summary>Creates or updates the venue and brings the edition's days in line with its date range.</summary>
    Task SyncVenueAndDaysAsync(EventEdition edition, string? venueName, string? venueAddress);

    /// <summary>The edition with its venue, days, off-by-default capabilities and reference counter, in one transaction.</summary>
    Task InsertWithChildrenAsync(EventEdition edition, Venue? venue, IReadOnlyList<EventDay> days,
        IReadOnlyList<EditionCapability> capabilities, ReferenceCounter counter);

    /// <summary>True when the edition has that capability row (every edition gets all of them at creation).</summary>
    Task<bool> SetCapabilityAsync(Guid editionId, Capability capability, bool enabled);

    Task<bool> IsCapabilityEnabledAsync(Guid editionId, Capability capability);
}

public interface IRatePlanDao : IBaseDao<RatePlan>
{
    /// <summary>The kinds of the rules in the edition's published version; empty when nothing is published.</summary>
    Task<List<RateKind>> RetrievePublishedKindsAsync(Guid editionId);
}

public interface IRatePlanVersionDao : IBaseDao<RatePlanVersion>
{
    /// <summary>Creates the edition's plan if it has none, then the next draft version with its rules, in one transaction.
    /// Null when the edition does not exist.</summary>
    Task<RatePlanVersion?> InsertDraftAsync(Guid editionId, Guid draftedBy, string? note, IReadOnlyList<RateRule> rules);

    /// <summary>The version if it belongs to the edition's plan, with its rules.</summary>
    Task<RatePlanVersion?> RetrieveForEditionAsync(Guid editionId, Guid versionId);

    /// <summary>Every version of the edition's plan with its rules, newest first. Empty when the edition has no plan.</summary>
    Task<List<RatePlanVersion>> RetrieveAllForEditionAsync(Guid editionId);

    /// <summary>Retires the plan's published version (if any) and publishes this one, in one transaction.</summary>
    Task PublishAsync(RatePlanVersion version);
}

// ---- Registration ----
public class StaffRegistrationRow
{
    public Guid Id { get; set; }
    public string Reference { get; set; } = string.Empty;
    public Guid PersonId { get; set; }
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public Gender? Gender { get; set; }
    public RegistrationState State { get; set; }
    public ParticipationMode ParticipationMode { get; set; }
    public string? AgeBand { get; set; }
    public bool HasHealthFlags { get; set; }
    public DateTime DateCreated { get; set; }

    /// <summary>Latest answer per permission kind. Kinds never answered are absent.</summary>
    public List<StaffConsentAnswer> Consents { get; set; } = [];

    /// <summary>Who registered them (the account holder). Null if none recorded.</summary>
    public string? RegistrantName { get; set; }
}

public class StaffConsentAnswer { public ConsentKind Kind { get; set; } public bool Accepted { get; set; } }

public class StaffRegistrationFilter
{
    public RegistrationState? State { get; set; }
    public ParticipationMode? Mode { get; set; }
    public string? AgeBand { get; set; }

    /// <summary>Matches a name or part of the reference, case-insensitively.</summary>
    public string? Text { get; set; }
}

public class StaffRegistrationStats
{
    public Dictionary<RegistrationState, int> ByState { get; set; } = [];
    public Dictionary<ParticipationMode, int> ByMode { get; set; } = [];
    public Dictionary<string, int> ByAgeBand { get; set; } = [];
    public List<AgeGenderCount> ByAgeAndGender { get; set; } = [];
    public int StaleDrafts { get; set; }
}

/// <summary>How many live registrations share one mode, one exact age on the reference date and one gender (null: not given).</summary>
public class AgeGenderCount
{
    public ParticipationMode Mode { get; set; }
    public int Age { get; set; }
    public Gender? Gender { get; set; }
    public int Count { get; set; }
}

public class StaffActorRow { public Guid PersonId { get; set; } public string Name { get; set; } = string.Empty; public RegistrationRole Role { get; set; } }

public class StaffHistoryRow
{
    public RegistrationState? FromState { get; set; }
    public RegistrationState ToState { get; set; }
    public string? ActorName { get; set; }
    public string? Reason { get; set; }
    public DateTime At { get; set; }
}

public class StaffRegistrationDetailRow
{
    public Registration Registration { get; set; } = null!;
    public Person Person { get; set; } = null!;
    public List<StaffActorRow> Actors { get; set; } = [];
    public List<StaffHistoryRow> History { get; set; } = [];
}

public interface IRegistrationDao : IBaseDao<Registration>
{
    /// <summary>Registrations the person is an actor on (as registrant or beneficiary), newest first.</summary>
    Task<List<Registration>> RetrieveForActorAsync(Guid personId);

    /// <summary>The registration if the person is its registrant or beneficiary; null otherwise (so it answers 404).</summary>
    Task<Registration?> RetrieveForActorAsync(Guid personId, Guid registrationId);

    /// <summary>The person's non-cancelled registration for the edition, if any.</summary>
    Task<Registration?> RetrieveActiveAsync(Guid personId, Guid editionId);

    /// <summary>Takes the next reference from the edition's counter, then inserts the registration, its actors and its first
    /// history row, in one transaction. False when the one-active-registration index refuses it.</summary>
    Task<bool> InsertNewAsync(Registration registration, string editionCode, IReadOnlyList<RegistrationActor> actors);

    /// <summary>One edition's registrations for the staff queue, newest first. Health is never read here, only whether flags exist.</summary>
    Task<PagerEntity<StaffRegistrationRow>> RetrieveStaffPagedAsync(Guid editionId, StaffRegistrationFilter filter, int page, int max);

    /// <summary>Counts for the staff dashboard. Stale drafts are untouched drafts older than <paramref name="staleBefore"/>.</summary>
    Task<StaffRegistrationStats> RetrieveStaffStatsAsync(Guid editionId, DateTime staleBefore);

    /// <summary>The registration with the names around it (person, actors, history), or null.</summary>
    Task<StaffRegistrationDetailRow?> RetrieveStaffDetailAsync(Guid registrationId);

    /// <summary>Updates the registration and appends the history row, in one transaction.</summary>
    Task TransitionAsync(Registration registration, RegistrationState from, string? reason, Guid actorPersonId);
}

public interface IConsentRecordDao : IBaseDao<ConsentRecord>
{
    /// <summary>The latest answer per kind.</summary>
    Task<List<ConsentRecord>> RetrieveCurrentAsync(Guid registrationId);

    /// <summary>Latest approved wording for the document, or null.</summary>
    Task<PolicyVersion?> RetrieveApprovedPolicyAsync(string documentId);
}

public interface IHealthDisclosureDao : IBaseDao<HealthDisclosure>
{
    Task<HealthDisclosure?> RetrieveForRegistrationAsync(Guid registrationId);

    /// <summary>One disclosure per registration: replaces any existing, in one transaction.</summary>
    Task ReplaceAsync(HealthDisclosure disclosure);
}

/// <summary>Reads of restricted data. Append-only; written before the data is returned.</summary>
public interface IAccessLogDao : IBaseDao<AccessLog>;

// ---- Staff: people, duplicates, spouses ----
public class StaffPersonRow
{
    public Guid Id { get; set; }
    public DateTime DateCreated { get; set; }
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public DateOnly? DateOfBirth { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public int Registrations { get; set; }
}

public class StaffPersonRelationRow { public string Relation { get; set; } = string.Empty; public Guid PersonId { get; set; } public string Name { get; set; } = string.Empty; }

public class StaffPersonRegistrationRow
{
    public Guid Id { get; set; }
    public string Reference { get; set; } = string.Empty;
    public string EditionName { get; set; } = string.Empty;
    public RegistrationState State { get; set; }
    public ParticipationMode Mode { get; set; }
}

public class StaffPersonDetailRow
{
    public Person Person { get; set; } = null!;
    public StaffPersonRelationRow? MergedInto { get; set; }
    public List<StaffPersonRelationRow> Relations { get; set; } = [];
    public List<StaffPersonRegistrationRow> Registrations { get; set; } = [];
}

public class DuplicatePairRow { public StaffPersonRow A { get; set; } = null!; public StaffPersonRow B { get; set; } = null!; }

/// <summary>What the merge rules need to know about two records, read under a lock inside the merge's transaction.</summary>
public class PersonMergeFacts
{
    public Person Survivor { get; set; } = null!;
    public Person Merged { get; set; } = null!;
    public bool SurvivorHasAccount { get; set; }
    public bool MergedHasAccount { get; set; }

    /// <summary>Editions both records have a live (not cancelled, rejected or expired) registration for.</summary>
    public List<string> ClashingEditions { get; set; } = [];

    public Guid? SurvivorSpouseId { get; set; }
    public Guid? MergedSpouseId { get; set; }

    /// <summary>True when a relationship or guardian authorization links the two records to each other.</summary>
    public bool RelatedToEachOther { get; set; }
}

public interface IStaffPeopleDao : IBaseDao<PersonRelationship>
{
    Task<PagerEntity<StaffPersonRow>> SearchAsync(string? text, int page, int max);
    Task<StaffPersonDetailRow?> RetrieveDetailAsync(Guid personId);

    /// <summary>Pairs with the same date of birth and family name and a matching first name, minus pairs staff already cleared.</summary>
    Task<List<DuplicatePairRow>> RetrieveDuplicatesAsync(int max);

    Task InsertDismissalAsync(DuplicateDismissal dismissal);
    Task<Guid?> RetrieveSpouseIdAsync(Guid personId);

    /// <summary>Writes both directions in one transaction.</summary>
    Task PairSpousesAsync(Guid a, Guid b);

    Task UnpairSpousesAsync(Guid a, Guid b);

    /// <summary>In one transaction: locks both people, reads the facts and hands them to <paramref name="check"/> (which throws to
    /// stop the merge), then moves everything <paramref name="mergedId"/> owns or did onto <paramref name="survivorId"/> and leaves
    /// the merged record inactive with <see cref="Person.MergedIntoPersonId"/> set. Returns how many rows moved, per table.</summary>
    Task<Dictionary<string, int>> MergeAsync(Guid survivorId, Guid mergedId, Action<PersonMergeFacts> check);
}

// ---- Staff: camp review ----
public class CampQueueRow
{
    public Guid RegistrationId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public Guid PersonId { get; set; }
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public int? AgeOnReferenceDate { get; set; }
    public RegistrationState State { get; set; }
    public bool GuardianConsentGiven { get; set; }
    public bool HasHealthFlags { get; set; }
    public CampDecisionKind? Decision { get; set; }
    public string? DecisionReason { get; set; }
    public DateTime? DecidedAt { get; set; }
}

public interface ICampDecisionDao : IBaseDao<CampDecision>
{
    /// <summary>Every live camp registration of the edition with its current decision (null while pending), oldest first.</summary>
    Task<List<CampQueueRow>> RetrieveQueueAsync(Guid editionId);

    /// <summary>One page of the queue, oldest first, with the whole queue's row count and approved count.</summary>
    Task<(List<CampQueueRow> Rows, int Count, int Approved)> RetrieveQueuePageAsync(Guid editionId, int page, int max, string? text = null);
}

// ---- Attendance and custody ----
/// <summary>A child on the check-in roster, with their custody record for the day (walk-in) or the stay (camper), if any.</summary>
public class CustodyRosterRow
{
    public Guid RegistrationId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public Guid PersonId { get; set; }
    public string GivenName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public int? AgeOnReferenceDate { get; set; }
    public Gender? Gender { get; set; }
    public ParticipationMode ParticipationMode { get; set; }
    public RegistrationState State { get; set; }
    public CampDecisionKind? CampDecision { get; set; }
    public bool HasHealthFlags { get; set; }
    public Guid? RecordId { get; set; }
    public DateTime? CheckedInAt { get; set; }
    public DateTime? CheckedOutAt { get; set; }
    public string? CollectorName { get; set; }
}

/// <summary>One check-in record, without names: a walk-in day or a camp stay, with who it was by gender and age.</summary>
public class AttendanceFact
{
    public ParticipationMode Mode { get; set; }
    /// <summary>The walk-in day; null for a camp stay.</summary>
    public DateOnly? Day { get; set; }
    public DateTime CheckedInAt { get; set; }
    public DateTime? CheckedOutAt { get; set; }
    public Gender? Gender { get; set; }
    public int? Age { get; set; }
    public string? AgeBand { get; set; }
}

public interface ICustodyDao : IBaseDao<DayAttendance>
{
    /// <summary>Every walk-in day record and camp stay of the edition, for the dashboard's check-in trends.</summary>
    Task<List<AttendanceFact>> RetrieveAttendanceFactsAsync(Guid editionId);

    /// <summary>The name of the parent or guardian who registered each child, by registration.</summary>
    Task<Dictionary<Guid, string>> RetrieveParentNamesAsync(List<Guid> registrationIds);

    /// <summary>The edition's walk-in and camp registrations of children up to <paramref name="maxAge"/>, live ones only, with
    /// each walk-in child's record for <paramref name="day"/> and each camper's stay. Text matches the child's name, the reference,
    /// or the name of the adult who registered them. <paramref name="registrationId"/> narrows it to one child.</summary>
    Task<List<CustodyRosterRow>> RetrieveRosterAsync(Guid editionId, DateOnly day, int maxAge, int maxCampAge, string? text, Guid? registrationId = null);

    Task<DayAttendance?> RetrieveDayAsync(Guid registrationId, DateOnly day);
    Task<CampStay?> RetrieveStayAsync(Guid registrationId);

    /// <summary>False when the child already has a record for that day (or that stay): the database refuses the second one.</summary>
    Task<bool> TryInsertDayAsync(DayAttendance record);
    Task<bool> TryInsertStayAsync(CampStay record);

    /// <summary>Writes the checkout fields only if the record is still open, in one statement. False when someone else checked the
    /// child out first, so two officers can never both release the same child.</summary>
    Task<bool> TryCheckOutAsync<T>(T record) where T : CustodyRecord;

    /// <summary>Clears the checkout of a closed record. False when it was not checked out.</summary>
    Task<bool> TryUndoCheckOutAsync<T>(Guid recordId) where T : CustodyRecord;

    /// <summary>Deletes an open record (a check-in made by mistake). False when it is gone or already checked out.</summary>
    Task<bool> TryDeleteOpenAsync<T>(Guid recordId) where T : CustodyRecord;
}
