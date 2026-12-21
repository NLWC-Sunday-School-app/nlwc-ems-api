using nlwc.ems.Core.Models;
using nlwc.ems.Dtos;

namespace nlwc.ems.Services.Implementations;

/// <summary>The on-site registration desk. Staff register a party on behalf of the adult who is present, through the same services
/// and rules a family uses online: the adult is the registrant (and guardian), answers the consents, and owns the family's contacts;
/// the staff member is recorded as an actor, on each consent (<c>CreatedBy</c>, <see cref="ConsentRecord.CapturedVia"/>) and in the
/// history. Everything is one transaction, so a refusal part-way leaves nothing behind.</summary>
public class DeskService(IUnitOfWork unitOfWork, IEditionDao editionDao, IPersonDao personDao, IAccountDao accountDao, IVerifiedContactDao contactDao,
    IGuardianAuthorizationDao guardianDao, IEmergencyContactDao emergencyContactDao, IRegistrationDao registrationDao,
    IRegistrationService registrationService, IDependantService dependantService, ICollectorService collectorService,
    IEmergencyContactService emergencyContactService, IHealthService healthService, IConsentService consentService,
    IRegistrationNotifier notifier, IAuditEventPublisher auditPublisher, ICampDecisionDao campDecisionDao) : IDeskService
{
    /// <summary>Why a camp place given at the desk needs no review: staff registered the camper in person.</summary>
    public const string DeskCampReason = "Registered on site at the registration desk";

    public async Task<DeskFamilyDto> GetFamilyAsync(Guid editionId, Guid personId)
    {
        var person = await personDao.RetrieveByIdAsync(personId) ?? throw new NotFoundException("Not found.");
        var dependants = new List<DeskDependantDto>();
        foreach (var d in await guardianDao.RetrieveDependantsAsync(personId))
            dependants.Add(new()
            {
                PersonId = d.PersonId, GivenName = d.GivenName, FamilyName = d.FamilyName, DateOfBirth = d.DateOfBirth, Gender = d.Gender, Relationship = d.Relationship,
                Reference = (await registrationDao.RetrieveActiveAsync(d.PersonId, editionId))?.Reference
            });
        return new DeskFamilyDto
        {
            PersonId = person.Id, GivenName = person.GivenName, FamilyName = person.FamilyName, DateOfBirth = person.DateOfBirth,
            HasEmail = await HasEmailAsync(person.Id),
            Reference = (await registrationDao.RetrieveActiveAsync(person.Id, editionId))?.Reference,
            Dependants = dependants,
            EmergencyContacts = (await emergencyContactDao.RetrieveForFamilyAsync(person.Id))
                .Select(c => new StaffEmergencyContactDto { FullName = c.FullName, Relationship = c.Relationship }).ToList()
        };
    }

    public async Task<DeskRegistrationResultDto> RegisterAsync(Guid staffPersonId, DeskRegistrationRequest request)
    {
        var edition = await editionDao.RetrieveByIdAsync(request.EditionId!.Value) ?? throw new NotFoundException("Edition not found.");
        if (!await DeskOpenAsync(edition))
            throw new AppException("Registration is closed for this event. To register walk-ins on event day, turn on on-site registration for the edition.",
                isConflict: true, code: "desk_closed");
        if (request.Self is null && request.Children.Count == 0)
            throw new ValidationException(["Choose who is attending: the adult, their children, or both."], "nothing_to_register");
        if (!request.ConsentsGiven)
            throw new ValidationException(["Confirm that the adult gave the required permissions."], "consents_required");
        var capture = request.ConsentCapture!.Value;

        var result = await unitOfWork.RunAsync(async () =>
        {
            var (contact, isNew) = await ResolveContactAsync(request.Contact!, registeringSelf: request.Self is not null);
            var registered = new List<DeskRegisteredDto>();

            foreach (var ec in request.EmergencyContacts) await emergencyContactService.AddAsync(contact.Id, ec);

            if (request.Self is { } self)
            {
                var name = $"{contact.GivenName} {contact.FamilyName}";
                var mode = self.ParticipationMode!.Value;
                RequireHealth(mode, self.Health, name);
                var reg = await Named(name, () => registrationService.CreateAtDeskAsync(staffPersonId, contact.Id,
                    new CreateRegistrationRequest { EditionId = edition.Id, ParticipationMode = mode }));
                if (self.Health is { } health) await Named(name, () => healthService.SetAsync(contact.Id, reg.Id, health));
                foreach (var kind in RegistrationRules.RequiredConsents(reg.AgeOnReferenceDate ?? 0, forSelf: true))
                    await consentService.RecordAsync(contact.Id, reg.Id, kind, true, capture);
                var review = await Named(name, () => registrationService.SubmitAtDeskAsync(staffPersonId, contact.Id, reg.Id));
                var campApproved = await ApproveCampAsync(staffPersonId, edition.Id, reg.Id, reg.Reference, mode, review.State);
                registered.Add(new() { RegistrationId = reg.Id, Reference = reg.Reference, PersonId = contact.Id, Name = name, ParticipationMode = mode, State = review.State,
                    CampApproved = campApproved });
            }

            foreach (var c in request.Children)
            {
                var child = await ResolveChildAsync(contact.Id, c);
                var name = $"{child.GivenName} {child.FamilyName}";
                var mode = c.ParticipationMode!.Value;
                RequireHealth(mode, c.Health, name);
                foreach (var collector in c.Collectors) await Named(name, () => collectorService.AddAsync(contact.Id, child.Id, collector));
                var reg = await Named(name, () => registrationService.CreateAtDeskAsync(staffPersonId, contact.Id,
                    new CreateRegistrationRequest { EditionId = edition.Id, PersonId = child.Id, ParticipationMode = mode }));
                if (c.Health is { } health) await Named(name, () => healthService.SetAsync(contact.Id, reg.Id, health));
                foreach (var kind in RegistrationRules.RequiredConsents(reg.AgeOnReferenceDate ?? 0))
                    await consentService.RecordAsync(contact.Id, reg.Id, kind, true, capture);
                if (c.MediaConsent is { } media) await consentService.RecordAsync(contact.Id, reg.Id, ConsentKind.Media, media, capture);
                var review = await Named(name, () => registrationService.SubmitAtDeskAsync(staffPersonId, contact.Id, reg.Id));
                var campApproved = await ApproveCampAsync(staffPersonId, edition.Id, reg.Id, reg.Reference, mode, review.State);
                registered.Add(new()
                {
                    RegistrationId = reg.Id, Reference = reg.Reference, PersonId = child.Id, Name = name, ParticipationMode = mode, State = review.State,
                    HoldsPass = review.HoldsPass, CampApproved = campApproved
                });
            }

            await auditPublisher.PublishAsync(new EntityAuditEvent
            {
                EntityType = nameof(Registration), RecordId = contact.Id.ToString(), DisplayName = $"{contact.GivenName} {contact.FamilyName}",
                Action = "registration.desk", EditionId = edition.Id,
                Detail = new { staffPersonId, newPerson = isNew, consentCapture = capture.ToString(), references = registered.Select(r => r.Reference).ToList() }
            });
            return new DeskRegistrationResultDto { ContactPersonId = contact.Id, Registrations = registered };
        });

        // After commit: a failed email never undoes the registration. One email lists every child the adult has registered.
        var firstChild = result.Registrations.FirstOrDefault(r => r.PersonId != result.ContactPersonId);
        if (firstChild is not null)
        {
            if (!await HasEmailAsync(result.ContactPersonId))
                result.EmailMessage = "No email address was given, so no confirmation email was sent.";
            else
            {
                try { result.EmailMessage = (await notifier.SendConfirmationAsync(result.ContactPersonId, firstChild.RegistrationId)).Message; }
                catch (Exception) { result.EmailMessage = "The confirmation email could not be sent. Resend it from the registration later."; }
            }
        }
        return result;
    }

    /// <summary>A camper registered at the desk is accepted straight away, without the camp review queue: the approval is recorded
    /// as the staff member's decision, with an audit entry, in the same transaction as the registration. The confirmation email
    /// sent afterwards already says the camp place is confirmed, so no separate approval email is sent.</summary>
    private async Task<bool> ApproveCampAsync(Guid staffPersonId, Guid editionId, Guid registrationId, string reference, ParticipationMode mode, RegistrationState state)
    {
        if (mode != ParticipationMode.Camp || state is not (RegistrationState.Submitted or RegistrationState.NeedsAction or RegistrationState.Confirmed)) return false;
        await campDecisionDao.InsertAsync(new CampDecision
        {
            Id = Guid.NewGuid(), RegistrationId = registrationId, Decision = CampDecisionKind.Approved, Reason = DeskCampReason, DecidedBy = staffPersonId
        });
        await auditPublisher.PublishAsync(new EntityAuditEvent
        {
            EntityType = nameof(Registration), RecordId = registrationId.ToString(), DisplayName = reference, Action = "camp.approved",
            Reason = DeskCampReason, EditionId = editionId
        });
        return true;
    }

    /// <summary>Open while the edition takes registrations; on event day too when the edition allows on-site registration.</summary>
    private async Task<bool> DeskOpenAsync(EventEdition edition)
        => edition.RegistrationWindow == RegistrationWindow.Open
           || (edition.LiveState == EditionLiveState.Live && await editionDao.IsCapabilityEnabledAsync(edition.Id, Capability.OnsiteRegistration));

    private async Task<bool> HasEmailAsync(Guid personId)
        => await accountDao.RetrieveByPersonIdAsync(personId) is not null || await contactDao.RetrieveEmailAsync(personId) is not null;

    /// <summary>The adult's date of birth is needed only when they register themself: an adult who only brings children may leave it
    /// out. When it is given, the adult must be 18 or over.</summary>
    private async Task<(Person Person, bool IsNew)> ResolveContactAsync(DeskContactRequest request, bool registeringSelf)
    {
        Person person;
        var isNew = request.PersonId is null;
        if (request.PersonId is { } id)
        {
            person = await personDao.RetrieveByIdAsync(id) ?? throw new NotFoundException("Person not found.");
            if (person.DateOfBirth is null)
            {
                // Same as the profile: set once. The desk can fill it in for someone who never did.
                if (request.DateOfBirth is { } dob)
                {
                    person.DateOfBirth = PersonRules.ValidateDateOfBirth(dob);
                    await personDao.UpdateAsync(person);
                }
                else if (registeringSelf)
                    throw new ValidationException([$"Enter {person.GivenName}'s date of birth to register them."], "dob_required");
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.GivenName) || string.IsNullOrWhiteSpace(request.FamilyName))
                throw new ValidationException(["Enter the adult's first name and family name."], "contact_details_required");
            if (registeringSelf && request.DateOfBirth is null)
                throw new ValidationException(["Enter the adult's date of birth to register them."], "dob_required");
            DateOnly? dob = request.DateOfBirth is { } given ? PersonRules.ValidateDateOfBirth(given) : null;

            // A contact already on file means the person probably is too: staff should find them rather than make a second record.
            var contacts = new List<VerifiedContact>();
            if (!string.IsNullOrWhiteSpace(request.Email))
            {
                var email = request.Email.Trim().ToLowerInvariant();
                if (await accountDao.EmailExistsAsync(email) || await contactDao.ExistsAsync(ContactKind.Email, email))
                    throw new AppException("That email address already belongs to someone. Search for them instead.", isConflict: true, code: "contact_exists");
                contacts.Add(new VerifiedContact { Id = Guid.NewGuid(), Kind = ContactKind.Email, Value = email });
            }
            if (!string.IsNullOrWhiteSpace(request.Phone))
            {
                var phone = PersonRules.NormalizePhone(request.Phone);
                if (await contactDao.ExistsAsync(ContactKind.Phone, phone))
                    throw new AppException("That phone number already belongs to someone. Search for them instead.", isConflict: true, code: "contact_exists");
                contacts.Add(new VerifiedContact { Id = Guid.NewGuid(), Kind = ContactKind.Phone, Value = phone });
            }

            person = await personDao.InsertAsync(new Person
            {
                Id = Guid.NewGuid(), GivenName = request.GivenName.Trim(), FamilyName = request.FamilyName.Trim(), MiddleName = request.MiddleName?.Trim(),
                DateOfBirth = dob, Gender = request.Gender
            });
            foreach (var c in contacts)
            {
                c.PersonId = person.Id;
                await contactDao.InsertAsync(c);
            }
        }

        // Only an adult registers at the desk: a child is registered by the parent or guardian who brought them.
        if (person.DateOfBirth is { } born && RegistrationRules.IsMinor(PersonRules.AgeOn(born, PersonRules.TodayLagos())))
            throw new ValidationException(["The person registering must be 18 or over. A child is registered by their parent or guardian."], "contact_must_be_adult");
        return (person, isNew);
    }

    private async Task<Person> ResolveChildAsync(Guid guardianPersonId, DeskChildRequest request)
    {
        Guid childId;
        if (request.PersonId is { } id)
        {
            if (await guardianDao.RetrieveActiveAsync(guardianPersonId, id) is null)
                throw new ValidationException(["That child is not linked to this adult."], "not_a_dependant");
            childId = id;
            var existing = await personDao.RetrieveByIdAsync(id) ?? throw new NotFoundException("Not found.");
            if (existing.Gender is null)
            {
                existing.Gender = PersonRules.RequireChildGender(request.Gender, existing.GivenName);
                await personDao.UpdateAsync(existing);
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.GivenName) || string.IsNullOrWhiteSpace(request.FamilyName) || request.DateOfBirth is null || request.Relationship is null)
                throw new ValidationException(["Enter each new child's first name, family name, date of birth and relationship."], "child_details_required");
            childId = await Named($"{request.GivenName.Trim()} {request.FamilyName.Trim()}", () => dependantService.AddAsync(guardianPersonId, new AddDependantRequest
            {
                GivenName = request.GivenName, FamilyName = request.FamilyName, DateOfBirth = request.DateOfBirth, Gender = request.Gender, Relationship = request.Relationship
            }));
        }
        return await personDao.RetrieveByIdAsync(childId) ?? throw new NotFoundException("Not found.");
    }

    private static void RequireHealth(ParticipationMode mode, HealthRequest? health, string name)
    {
        if (RegistrationRules.IsPhysical(mode) && health is null)
            throw new ValidationException([$"{name}: answer the health questions (day and camp attendance need them)."], "health_required");
    }

    /// <summary>Puts the person's name in front of a refusal, so staff registering a family can tell whose it is.</summary>
    private static async Task<T> Named<T>(string name, Func<Task<T>> work)
    {
        try { return await work(); }
        catch (ValidationException e) { throw new ValidationException(e.Errors.Select(m => $"{name}: {m}").ToList(), e.Code); }
        catch (AppException e) { throw new AppException($"{name}: {e.Message}", e.IsConflict, e.Code); }
    }

    private static async Task Named(string name, Func<Task> work) => await Named(name, async () => { await work(); return true; });
}
