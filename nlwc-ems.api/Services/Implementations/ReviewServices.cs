using Microsoft.Extensions.Options;
using nlwc.ems.Core.Models;
using nlwc.ems.Dtos;
using nlwc.ems.Services.Messaging;
using nlwc.ems.Services.Options;

namespace nlwc.ems.Services.Implementations;

public class StaffPeopleService(IStaffPeopleDao peopleDao, IPersonDao personDao, IAuditEventPublisher auditPublisher, IUnitOfWork unitOfWork,
    IAccountDao accountDao, IVerifiedContactDao contactDao, IRoleGrantDao grantDao, IMailer mailer, ILogger<StaffPeopleService> logger)
    : BaseService<PersonRelationship>(peopleDao), IStaffPeopleService
{
    private const int MaxPairs = 100;

    private static StaffPersonSummaryDto ToDto(StaffPersonRow r) => new()
    {
        Id = r.Id, GivenName = r.GivenName, FamilyName = r.FamilyName, DateOfBirth = r.DateOfBirth, City = r.City, Country = r.Country, Registrations = r.Registrations
    };

    public async Task<PagerEntity<StaffPersonSummaryDto>> SearchAsync(string? text, int page, int max)
    {
        var rows = await peopleDao.SearchAsync(text, page, max);
        return new PagerEntity<StaffPersonSummaryDto> { Page = rows.Page, Max = rows.Max, Count = rows.Count, Data = rows.Data.Select(ToDto).ToList() };
    }

    public async Task<StaffPersonDetailDto> GetDetailAsync(Guid personId, bool includeContacts = false)
    {
        var d = await peopleDao.RetrieveDetailAsync(personId) ?? throw new NotFoundException("Not found.");
        var account = await accountDao.RetrieveByPersonIdAsync(personId);
        var emailContact = await contactDao.RetrieveEmailAsync(personId);
        return new StaffPersonDetailDto
        {
            MiddleName = d.Person.MiddleName,
            // Contact details only for staff who can correct them: everyone else sees who someone is, not how to reach them.
            Email = includeContacts ? account?.Email ?? emailContact?.Value : null,
            EmailVerified = includeContacts && emailContact is { VerifiedAt: not null }
                            && (account is null || string.Equals(emailContact.Value, account.Email, StringComparison.OrdinalIgnoreCase)),
            Phone = includeContacts ? (await contactDao.RetrievePhoneAsync(personId))?.Value : null,
            HasAccount = account is not null,
            IsStaff = account is not null && await IsStaffAsync(account.Id),
            Person = new StaffPersonSummaryDto
            {
                Id = d.Person.Id, GivenName = d.Person.GivenName, FamilyName = d.Person.FamilyName, DateOfBirth = d.Person.DateOfBirth,
                City = d.Person.City, Country = d.Person.Country, Registrations = d.Registrations.Count
            },
            Gender = d.Person.Gender,
            Relations = d.Relations.Select(r => new StaffPersonRelationDto { Relation = r.Relation, PersonId = r.PersonId, Name = r.Name }).ToList(),
            Registrations = d.Registrations.Select(r => new StaffPersonRegistrationDto { Id = r.Id, Reference = r.Reference, EditionName = r.EditionName, State = r.State, Mode = r.Mode }).ToList(),
            MergedInto = d.MergedInto is { } m ? new StaffPersonRelationDto { Relation = m.Relation, PersonId = m.PersonId, Name = m.Name } : null
        };
    }

    public async Task<IReadOnlyList<DuplicatePairDto>> GetDuplicatesAsync()
        => (await peopleDao.RetrieveDuplicatesAsync(MaxPairs)).Select(p => new DuplicatePairDto { A = ToDto(p.A), B = ToDto(p.B) }).ToList();

    public async Task DismissDuplicateAsync(Guid staffPersonId, Guid personAId, Guid personBId, string reason)
    {
        if (personAId == personBId) throw new ValidationException(["Pick two different people."], "same_person");
        await RequirePersonAsync(personAId);
        await RequirePersonAsync(personBId);
        var (a, b) = personAId.CompareTo(personBId) < 0 ? (personAId, personBId) : (personBId, personAId);   // one row per pair
        try
        {
            await peopleDao.InsertDismissalAsync(new DuplicateDismissal { Id = Guid.NewGuid(), PersonAId = a, PersonBId = b, Reason = reason.Trim(), DismissedBy = staffPersonId });
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException)
        {
            throw new AppException("This pair was already reviewed.", isConflict: true, code: "already_reviewed");
        }
    }

    public async Task<MergePeopleResultDto> MergeAsync(Guid staffPersonId, Guid survivorId, Guid mergedId, string reason)
    {
        if (survivorId == mergedId) throw new ValidationException(["Pick two different people."], "same_person");
        PersonMergeFacts? facts = null;
        var moved = await peopleDao.MergeAsync(survivorId, mergedId, f => { PersonRules.CheckMerge(f, staffPersonId); facts = f; });
        await auditPublisher.PublishAsync(new EntityAuditEvent
        {
            EntityType = nameof(Person), RecordId = survivorId.ToString(), DisplayName = "People merged", Action = "person.merged", Reason = reason.Trim(),
            Detail = new
            {
                survivorId, mergedId,
                mergedName = $"{facts!.Merged.GivenName} {facts.Merged.FamilyName}".Trim(), mergedDateOfBirth = facts.Merged.DateOfBirth,
                moved
            }
        });
        return new MergePeopleResultDto { SurvivorPersonId = survivorId, Moved = moved };
    }

    public async Task PairSpousesAsync(Guid staffPersonId, Guid personId, Guid spouseId, string reason)
    {
        if (personId == spouseId) throw new ValidationException(["A person can't be their own spouse."], "same_person");
        foreach (var id in new[] { personId, spouseId })
        {
            var person = await RequirePersonAsync(id);
            if (person.DateOfBirth is not { } dob || PersonRules.AgeOn(dob, DateOnly.FromDateTime(DateTime.UtcNow)) < RegistrationRules.AdultAge)
                throw new ValidationException([$"{person.GivenName} {person.FamilyName} must be an adult with a date of birth on file."], "spouse_must_be_adult");
            if (await peopleDao.RetrieveSpouseIdAsync(id) is not null)
                throw new AppException($"{person.GivenName} {person.FamilyName} already has a spouse on record. Remove that link first.", isConflict: true, code: "already_paired");
        }
        await peopleDao.PairSpousesAsync(personId, spouseId);
        await auditPublisher.PublishAsync(new EntityAuditEvent
        {
            EntityType = nameof(PersonRelationship), RecordId = personId.ToString(), DisplayName = "Spouses paired", Action = "spouse.paired",
            Reason = reason.Trim(), Detail = new { personId, spouseId }
        });
    }

    public async Task UnpairSpousesAsync(Guid staffPersonId, Guid personId, string reason)
    {
        await RequirePersonAsync(personId);
        var spouseId = await peopleDao.RetrieveSpouseIdAsync(personId) ?? throw new NotFoundException("This person has no spouse on record.");
        await peopleDao.UnpairSpousesAsync(personId, spouseId);
        await auditPublisher.PublishAsync(new EntityAuditEvent
        {
            EntityType = nameof(PersonRelationship), RecordId = personId.ToString(), DisplayName = "Spouses unpaired", Action = "spouse.unpaired",
            Reason = reason.Trim(), Detail = new { personId, spouseId }
        });
    }

    private async Task<Person> RequirePersonAsync(Guid id) => await personDao.RetrieveByIdAsync(id) ?? throw new NotFoundException("Person not found.");

    private async Task<bool> IsStaffAsync(Guid accountId) => (await grantDao.RetrieveActiveForAccountAsync(accountId)).Count > 0;

    public async Task<StaffUpdatePersonResultDto> UpdateAsync(Guid staffPersonId, Guid personId, StaffUpdatePersonRequest request, bool canChangeStaffEmail)
    {
        var givenName = request.GivenName.Trim();
        var familyName = request.FamilyName.Trim();
        if (givenName.Length == 0 || familyName.Length == 0) throw new ValidationException(["Enter the first name and family name."], "name_required");
        var reason = request.Reason.Trim();
        if (reason.Length == 0) throw new ValidationException(["Say why you are changing this record."], "reason_required");
        var newEmail = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim().ToLowerInvariant();
        if (newEmail is not null && !(System.Net.Mail.MailAddress.TryCreate(newEmail, out var parsed) && parsed.Address == newEmail && newEmail.Contains('.')))
            throw new ValidationException(["Enter a valid email address."], "invalid_email");
        var newPhone = string.IsNullOrWhiteSpace(request.Phone) ? null : PersonRules.NormalizePhone(request.Phone);

        string? oldSignInEmail = null;
        var result = await unitOfWork.RunAsync(async () =>
        {
            var person = await RequirePersonAsync(personId);
            if (person.Status != BaseStatus.Active)
                throw new AppException("This record was merged into another one. Edit that record instead.", isConflict: true, code: "person_merged");

            var changes = new List<string>();
            void Track(string field, object? before, object? after) { if (!Equals(before, after)) changes.Add(field); }

            // Who they are.
            DateOnly? dob = request.DateOfBirth is { } given ? PersonRules.ValidateDateOfBirth(given) : null;
            if (dob is null && person.DateOfBirth is not null)
                throw new ValidationException(["A date of birth can be corrected but not removed."], "dob_required");
            var middle = string.IsNullOrWhiteSpace(request.MiddleName) ? null : request.MiddleName.Trim();
            if (dob is { } born && RegistrationRules.IsMinor(PersonRules.AgeOn(born, PersonRules.TodayLagos())))
                PersonRules.RequireChildGender(request.Gender, givenName);
            Track("given name", person.GivenName, givenName);
            Track("middle name", person.MiddleName, middle);
            Track("family name", person.FamilyName, familyName);
            Track("date of birth", person.DateOfBirth, dob);
            Track("gender", person.Gender, request.Gender);
            person.GivenName = givenName; person.MiddleName = middle; person.FamilyName = familyName; person.DateOfBirth = dob; person.Gender = request.Gender;

            // Email: for someone with an account it is also their sign-in name.
            var account = await accountDao.RetrieveByPersonIdAsync(personId);
            var emailContact = await contactDao.RetrieveEmailAsync(personId);
            var currentEmail = account?.Email ?? emailContact?.Value;
            if (!string.Equals(currentEmail, newEmail, StringComparison.OrdinalIgnoreCase))
            {
                if (newEmail is not null && ((await accountDao.RetrieveByEmailAsync(newEmail)) is { } other && other.PersonId != personId
                                             || await contactDao.HeldByAnotherAsync(ContactKind.Email, newEmail, personId)))
                    throw new AppException("That email address already belongs to someone else. If they are the same person, merge the two records instead.",
                        isConflict: true, code: "contact_exists");
                if (account is not null)
                {
                    if (newEmail is null)
                        throw new ValidationException([$"{givenName} signs in with their email, so it cannot be removed. Enter the correct address instead."], "email_required");
                    // A staff member's sign-in is how they reach other people's data: only someone who can manage staff may move it.
                    if (!canChangeStaffEmail && await IsStaffAsync(account.Id))
                        throw new ForbiddenException("Only a Super Admin can change the sign-in email of someone who holds a staff role.", "staff_email_protected");
                    oldSignInEmail = account.Email;
                    account.Email = newEmail;
                    await accountDao.UpdateAsync(account);
                }
                if (emailContact is not null && newEmail is null) await contactDao.RemoveAsync(emailContact);
                else if (emailContact is not null) { emailContact.Value = newEmail!; emailContact.VerifiedAt = null; await contactDao.UpdateAsync(emailContact); }
                else if (newEmail is not null) await contactDao.InsertAsync(new VerifiedContact { Id = Guid.NewGuid(), PersonId = personId, Kind = ContactKind.Email, Value = newEmail });
                changes.Add(account is null ? "email" : "sign-in email");
            }

            var phoneContact = await contactDao.RetrievePhoneAsync(personId);
            if (phoneContact?.Value != newPhone)
            {
                if (newPhone is not null && await contactDao.HeldByAnotherAsync(ContactKind.Phone, newPhone, personId))
                    throw new AppException("That phone number already belongs to someone else. If they are the same person, merge the two records instead.",
                        isConflict: true, code: "contact_exists");
                if (phoneContact is not null && newPhone is null) await contactDao.RemoveAsync(phoneContact);
                else if (phoneContact is not null) { phoneContact.Value = newPhone!; phoneContact.VerifiedAt = null; await contactDao.UpdateAsync(phoneContact); }
                else await contactDao.InsertAsync(new VerifiedContact { Id = Guid.NewGuid(), PersonId = personId, Kind = ContactKind.Phone, Value = newPhone! });
                changes.Add("phone");
            }

            if (changes.Count == 0) return new StaffUpdatePersonResultDto();
            await personDao.UpdateAsync(person);
            await auditPublisher.PublishAsync(new EntityAuditEvent
            {
                EntityType = nameof(Person), RecordId = personId.ToString(), DisplayName = $"{givenName} {familyName}", Action = "person.updated_by_staff",
                Reason = reason, Detail = new { staffPersonId, changed = changes }
            });
            return new StaffUpdatePersonResultDto();
        });

        // After commit: both addresses hear about a sign-in email change, so a change nobody asked for is noticed.
        if (oldSignInEmail is not null && newEmail is not null)
        {
            try
            {
                var data = new Dictionary<string, string> { ["old_email"] = oldSignInEmail, ["new_email"] = newEmail };
                await mailer.SendAsync(oldSignInEmail, "email_changed", data);
                await mailer.SendAsync(newEmail, "email_changed", data);
                result.EmailMessage = $"The sign-in email is now {newEmail}. A notice was sent to both the old and the new address.";
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "The sign-in email change notice for person {Person} could not be sent.", personId);
                result.EmailMessage = $"The sign-in email is now {newEmail}, but the notice to the old and new address could not be sent.";
            }
        }
        return result;
    }
}

public class CampReviewService(ICampDecisionDao decisionDao, IRegistrationDao registrationDao, IEditionDao editionDao, IAuditEventPublisher auditPublisher,
    IRegistrationNotifier notifier)
    : BaseService<CampDecision>(decisionDao), ICampReviewService
{
    public async Task<CampQueueDto> GetQueueAsync(Guid editionId, bool includeHealthFlags, int page, int max, string? text = null)
    {
        var edition = await editionDao.RetrieveByIdAsync(editionId) ?? throw new NotFoundException("Edition not found.");
        var (rows, count, approved) = await decisionDao.RetrieveQueuePageAsync(editionId, page, max, text);
        return new CampQueueDto
        {
            Capacity = edition.CampCapacity,
            Approved = approved, Page = page, Max = max, Count = count,
            Rows = rows.Select(r => new CampQueueItemDto
            {
                RegistrationId = r.RegistrationId, Reference = r.Reference, PersonId = r.PersonId, GivenName = r.GivenName, FamilyName = r.FamilyName,
                Age = r.AgeOnReferenceDate, State = r.State, GuardianConsentGiven = r.GuardianConsentGiven,
                HasHealthFlags = includeHealthFlags ? r.HasHealthFlags : null,
                Decision = r.Decision, DecisionReason = r.DecisionReason, DecidedAt = r.DecidedAt
            }).ToList()
        };
    }

    public async Task<string?> DecideAsync(Guid staffPersonId, Guid registrationId, CampDecisionKind decision, string reason)
    {
        var registration = await registrationDao.RetrieveByIdAsync(registrationId) ?? throw new NotFoundException("Not found.");
        var queue = await decisionDao.RetrieveQueueAsync(registration.EditionId);
        var row = queue.FirstOrDefault(r => r.RegistrationId == registrationId)
            ?? throw new AppException("Only a submitted camp request can be reviewed.", isConflict: true, code: "camp_not_reviewable");

        if (decision == CampDecisionKind.Approved)
        {
            var capacity = await RequireCapacityAsync(registration.EditionId);
            // Someone already approved keeps their place when their own decision is re-saved.
            var others = queue.Count(r => r.Decision == CampDecisionKind.Approved && r.RegistrationId != registrationId);
            if (others >= capacity)
                throw new AppException("Camp is full. Waitlist this person instead.", isConflict: true, code: "camp_full");
        }

        return await RecordAsync(staffPersonId, registration.EditionId, row, decision, reason.Trim());
    }

    public async Task<CampBulkDecisionResultDto> DecideManyAsync(Guid staffPersonId, Guid editionId, IReadOnlyCollection<Guid> registrationIds, CampDecisionKind decision, string reason)
    {
        var ids = registrationIds.Distinct().ToList();
        if (ids.Count == 0) throw new AppException("Choose at least one camp request.", code: "camp_none_selected");
        var queue = await decisionDao.RetrieveQueueAsync(editionId);
        var byId = queue.ToDictionary(r => r.RegistrationId);
        // All or nothing: a selection with anyone who cannot be reviewed here saves no decision at all.
        if (ids.Any(id => !byId.ContainsKey(id)))
            throw new AppException("Some of the selected requests can no longer be reviewed. Refresh the list and try again.", isConflict: true, code: "camp_not_reviewable");

        var rows = ids.Select(id => byId[id]).ToList();
        var changing = rows.Where(r => r.Decision != decision).ToList();

        if (decision == CampDecisionKind.Approved)
        {
            var capacity = await RequireCapacityAsync(editionId);
            var approved = queue.Count(r => r.Decision == CampDecisionKind.Approved);
            var left = Math.Max(capacity - approved, 0);
            if (changing.Count > left)
                throw new AppException($"Only {left} camp place{(left == 1 ? "" : "s")} left, and {changing.Count} of the selected requests are not yet approved. Approve fewer, or waitlist the rest.",
                    isConflict: true, code: "camp_full");
        }

        var result = new CampBulkDecisionResultDto { Unchanged = rows.Count - changing.Count };
        var trimmed = reason.Trim();
        foreach (var row in changing)
        {
            var emailMessage = await RecordAsync(staffPersonId, editionId, row, decision, trimmed);
            result.Decided++;
            if (emailMessage is not null) result.EmailMessages.Add($"{row.GivenName} {row.FamilyName}: {emailMessage}");
        }
        return result;
    }

    public async Task<CampResendResultDto> ResendApprovalEmailsAsync(Guid staffPersonId, Guid editionId, IReadOnlyCollection<Guid> registrationIds, string reason)
    {
        var ids = registrationIds.Distinct().ToList();
        if (ids.Count == 0) throw new AppException("Choose at least one camp request.", code: "camp_none_selected");
        var byId = (await decisionDao.RetrieveQueueAsync(editionId)).ToDictionary(r => r.RegistrationId);
        if (ids.Any(id => !byId.ContainsKey(id)))
            throw new AppException("Some of the selected requests are not in this event's camp list. Refresh the list and try again.", isConflict: true, code: "camp_not_reviewable");

        var result = new CampResendResultDto();
        var trimmed = reason.Trim();
        foreach (var row in ids.Select(id => byId[id]))
        {
            if (row.Decision != CampDecisionKind.Approved) { result.NotApproved++; continue; }
            var sent = await notifier.NotifyCampApprovedAsync(row.RegistrationId);
            await auditPublisher.PublishAsync(new EntityAuditEvent
            {
                EntityType = nameof(Registration), RecordId = row.RegistrationId.ToString(), DisplayName = row.Reference, EditionId = editionId, Reason = trimmed,
                Action = sent.Sent ? "camp.approval_email_resent" : "camp.approval_email_resend_failed", Detail = new { sent.Message }
            });
            if (sent.Sent) result.Sent++;
            else result.Failed.Add(new CampEmailFailureDto { RegistrationId = row.RegistrationId, Name = $"{row.GivenName} {row.FamilyName}".Trim(), Message = sent.Message });
        }
        return result;
    }

    private async Task<int> RequireCapacityAsync(Guid editionId)
    {
        var edition = await editionDao.RetrieveByIdAsync(editionId) ?? throw new NotFoundException("Edition not found.");
        return edition.CampCapacity
            ?? throw new AppException("Set the camp capacity before approving anyone.", isConflict: true, code: "camp_capacity_not_set");
    }

    /// <summary>Saves one decision with its audit entry, and emails the family when the request first becomes an approval.</summary>
    private async Task<string?> RecordAsync(Guid staffPersonId, Guid editionId, CampQueueRow row, CampDecisionKind decision, string reason)
    {
        await decisionDao.InsertAsync(new CampDecision { Id = Guid.NewGuid(), RegistrationId = row.RegistrationId, Decision = decision, Reason = reason, DecidedBy = staffPersonId });
        await auditPublisher.PublishAsync(new EntityAuditEvent
        {
            EntityType = nameof(Registration), RecordId = row.RegistrationId.ToString(), DisplayName = row.Reference, Action = $"camp.{decision.ToString().ToLowerInvariant()}",
            Reason = reason, EditionId = editionId
        });

        // The family hears once, when the request first becomes an approval; re-saving an approval does not email again.
        if (decision != CampDecisionKind.Approved || row.Decision == CampDecisionKind.Approved) return null;
        return (await notifier.NotifyCampApprovedAsync(row.RegistrationId)).Message;
    }
}

public class RegistrationNotifier(IRegistrationDao registrationDao, IPersonDao personDao, IAccountDao accountDao, IEditionDao editionDao,
    ICampDecisionDao campDecisionDao, IEmergencyContactDao contactDao, IVerifiedContactDao verifiedContactDao, IEmailService email, IOptions<EmailOptions> options,
    ILogger<RegistrationNotifier> logger) : IRegistrationNotifier
{
    // A List, not an array: on C# 14 an array's Contains binds to the span overload, which EF Core 9 cannot translate inside a query.
    private static readonly List<RegistrationState> Live = [RegistrationState.Submitted, RegistrationState.NeedsAction, RegistrationState.Confirmed, RegistrationState.Completed];

    public async Task NotifyRegisteredAsync(Guid guardianPersonId, Guid registrationId)
    {
        try
        {
            await SendConfirmationAsync(guardianPersonId, registrationId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The registration confirmation email for {Registration} could not be sent.", registrationId);
        }
    }

    public async Task<ConfirmationSendResult> SendConfirmationAsync(Guid guardianPersonId, Guid registrationId)
    {
        var registration = await registrationDao.RetrieveByIdAsync(registrationId);
        if (registration is null) return new(false, "Registration not found.");
        if (registration.PersonId == guardianPersonId) return new(false, "This is an adult's own registration; no confirmation email is sent for it.");   // an adult registering themself is not this email

        // Only Bible Bootcamp has a confirmation template so far; other programmes get theirs when it is designed.
        if (await editionDao.RetrieveTemplateCodeAsync(registration.EditionId) != "BB")
        {
            logger.LogInformation("No confirmation email template for the programme of registration {Registration}; nothing sent.", registration.Reference);
            return new(false, "This programme has no confirmation email yet.");
        }
        // A parent registered at the desk may have no account, only the email address they gave there.
        var address = (await accountDao.RetrieveByPersonIdAsync(guardianPersonId))?.Email ?? (await verifiedContactDao.RetrieveEmailAsync(guardianPersonId))?.Value;
        var guardian = await personDao.RetrieveByIdAsync(guardianPersonId);
        var edition = await editionDao.RetrieveByIdAsync(registration.EditionId);
        if (address is null || guardian is null || edition is null) return new(false, "The parent or guardian has no email address to send to.");

        // Every child this guardian has registered for the event, so a second child's email lists both.
        var camp = (await campDecisionDao.RetrieveQueueAsync(edition.Id)).ToDictionary(r => r.RegistrationId);
        var children = new List<ConfirmationChild>();
        foreach (var r in (await registrationDao.RetrieveForActorAsync(guardianPersonId))
                     .Where(r => r.EditionId == edition.Id && r.PersonId != guardianPersonId && Live.Contains(r.State)).OrderBy(r => r.DateCreated))
        {
            var child = await personDao.RetrieveByIdAsync(r.PersonId);
            if (child is null) continue;
            var (label, pending) = Status(r, camp.GetValueOrDefault(r.Id));
            children.Add(new ConfirmationChild(child.GivenName, $"{child.GivenName} {child.FamilyName}", r.AgeOnReferenceDate, r.Reference, r.ParticipationMode, label, pending));
        }
        if (children.Count == 0) return new(false, "There are no live registrations to confirm.");

        var venue = edition.Venue;
        // The parent or guardian who registered is always the first person who may collect the children, then anyone else the family named.
        var pickupPersons = new List<string> { $"{guardian.GivenName} {guardian.FamilyName}".Trim() };
        foreach (var c in await contactDao.RetrieveForFamilyAsync(guardianPersonId))
            if (!pickupPersons.Contains(c.FullName, StringComparer.OrdinalIgnoreCase)) pickupPersons.Add(c.FullName);
        var html = RegistrationConfirmationEmail.Render(guardian.GivenName,
            new ConfirmationEdition(edition.Name, edition.StartsOn, edition.EndsOn, venue?.Name, venue?.Address,
                edition.PickupWindowStart, edition.PickupWindowEnd),
            children, options.Value.WebBaseUrl, pickupPersons);
        var sent = await email.SendEmailAsync(new Mailer(address, guardian.GivenName), null, RegistrationConfirmationEmail.Subject(edition.Name), html);
        return sent ? new(true, $"Confirmation email sent to {address}.") : new(false, "The email was not sent. Check that SendGrid is set up on the server (API key, verified sender) and see the API log for the reason.");
    }

    public async Task<ConfirmationSendResult> NotifyCampApprovedAsync(Guid registrationId)
    {
        try
        {
            var d = await registrationDao.RetrieveStaffDetailAsync(registrationId);
            if (d is null) return new(false, "Registration not found.");
            var guardianId = d.Actors.FirstOrDefault(a => a.PersonId != d.Registration.PersonId && a.Role is RegistrationRole.Guardian or RegistrationRole.Registrant)?.PersonId;
            if (guardianId is not { } gid) return new(false, "No approval email was sent: this registration has no parent or guardian on file.");

            var address = (await accountDao.RetrieveByPersonIdAsync(gid))?.Email ?? (await verifiedContactDao.RetrieveEmailAsync(gid))?.Value;
            var guardian = await personDao.RetrieveByIdAsync(gid);
            var edition = await editionDao.RetrieveByIdAsync(d.Registration.EditionId);
            if (address is null || guardian is null || edition is null) return new(false, "No approval email was sent: the parent or guardian has no email address.");

            var venue = edition.Venue;
            var html = CampApprovedEmail.Render(guardian.GivenName,
                new CampApprovedChild(d.Person.GivenName, $"{d.Person.GivenName} {d.Person.FamilyName}", d.Registration.AgeOnReferenceDate, d.Registration.Reference),
                new ConfirmationEdition(edition.Name, edition.StartsOn, edition.EndsOn, venue?.Name, venue?.Address, edition.PickupWindowStart, edition.PickupWindowEnd),
                options.Value.WebBaseUrl);
            var sent = await email.SendEmailAsync(new Mailer(address, guardian.GivenName), null, CampApprovedEmail.Subject(d.Person.GivenName, edition.Name), html);
            return sent ? new(true, $"Approval email sent to {address}.")
                : new(false, "The approval email was not sent. Check that SendGrid is set up on the server (API key, verified sender) and see the API log for the reason.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The camp approval email for {Registration} could not be sent.", registrationId);
            return new(false, "The approval email could not be sent. See the API log for the reason.");
        }
    }

    private static (string Label, bool Pending) Status(Registration r, CampQueueRow? camp)
    {
        if (r.ParticipationMode == ParticipationMode.Camp)
            return camp?.Decision switch
            {
                CampDecisionKind.Approved => ("Camp place confirmed", false),
                CampDecisionKind.Waitlisted => ("On the camp waitlist", true),
                CampDecisionKind.Declined => ("Camp is not available", true),
                _ => ("Pending our team's review", true)
            };
        return r.State switch
        {
            RegistrationState.Confirmed or RegistrationState.Completed => ("Confirmed", false),
            RegistrationState.NeedsAction => ("Needs your attention", true),
            _ => ("Awaiting payment", true)
        };
    }
}
