# ADR-0010: An on-site registration desk in the admin console
Status: Accepted (provisional) · 18 Dec 2026 · revises ADR-0007 cut line item 1

**Context:** ADR-0007 cut the registration desk and said "staff enter via admin registrations", but no endpoint or screen ever let staff create a registration. The BRD still expects one (section 8.6 "Onsite registration desk", the Registration Officer's "onsite registrations", D-20). Walk-ins arrive without an account, often without an email address, and on event day after online registration has closed.

**Decision:**
- `POST /api/v1/admin/registration/desk` registers a whole party in one transaction: the adult who is present (new or existing, with no account created), themself and/or their children (existing dependants or new ones), the family's emergency contacts and each child's pick-up persons, health answers, and the consents. A refusal anywhere leaves nothing behind. `GET .../desk/family/{personId}?editionId=` shows the adult's dependants and any registration they already have.
- It needs `registrations:edit` and `people:edit` on the edition, with MFA (the `registration_officer` role has both).
- The same rules as online apply, through the same services: eligibility, camp ages, one active registration, required consents and health. The adult is the registrant and guardian and the one who answers the consents (`AnsweredBy`), as online (ADR-0009). The staff member is a `Staff` actor on the registration, the actor on its history row, and the `CreatedBy` on each consent, which also records `CapturedVia` (`Verbal` or `Paper`).
- Only an adult (18 or over today) registers at the desk; a child comes with a parent or guardian.
- The desk is open while the registration window is open, and on event day (`LiveState = Live`) when the edition's `OnsiteRegistration` capability is on. Online self-registration is unaffected.
- The officer can write health answers but not read them back (`health:view` is still needed to reveal them).
- A new person's email and phone are kept as unverified contacts, and must not already belong to someone (`contact_exists`), which sends staff back to search. The confirmation email goes to the account email, or else that address.
- Desk registrations go through camp review like any other.

**Not yet:** a link inviting a desk-registered adult to claim their record and set a password (`AccountClaim` exists but has no flow); searching people by phone or email; a printed pass.
