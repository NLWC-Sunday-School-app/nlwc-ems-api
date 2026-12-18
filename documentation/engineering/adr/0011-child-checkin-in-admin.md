# ADR-0011: Child check-in and check-out in the admin console
Status: Accepted (provisional) · 18 Dec 2026 · supersedes ADR-0004 for now; narrows ADR-0006

**Context:** Bible Bootcamp starts on 21 Dec 2026. ADR-0004 put check-in in its own PWA (`nlwc-ems-checkin`), which needs its own sign-in origin, CORS/CSRF settings, device registration and CI. That repo is still a placeholder. Walk-in children come and go every day; campers arrive on the first day and leave on the last.

**Decision:**
- Check-in is done **only from the admin console**, at `/checkin` ("Child check-in"), which works on phones in a browser. No check-in work goes into `nlwc-ems-checkin` until this ADR is revisited. The API (`api/v1/admin/checkin`) does not depend on which client calls it, so a separate app can come later without rework.
- Two records, two tables:
  - `day_attendances`: a walk-in (`Day`) child's check-in and check-out for **one event day**, one row per registration per day (unique). Monday's checkout does not touch Tuesday.
  - `camp_stays`: a camper's **arrival once and departure once**, one row per registration (unique). No daily roll-call.
- Who is on the roster: walk-in and camp registrations of children aged 16 or under (on the reference date) that are live. A walk-in must be Confirmed; a camper's camp request must be Approved. Others are shown with the reason and sent to the desk.
- Check-in happens only today (edition timezone) on an event day, and needs the edition's `DailyCheckin` capability.
- **Never released on a scan or a tap alone:** checkout names the adult from the child's list (their guardians, the family's pick-up persons, and collectors named for the child who are valid that day) and requires the officer's identity confirmation. An adult on no list can be accepted only by a supervisor (`custody:view`), with their name, relationship and a reason.
- Two simultaneous checkouts of the same child: one wins, the other gets `already_checked_out` (a conditional update).
- A supervisor can undo the latest step (checkout, then check-in) with a reason; what it removed is kept in the audit chain. Each step is audited (`custody.day_checkin`, `custody.day_checkout`, `custody.camp_arrival`, `custody.camp_departure`, and `..._reversed`).
- Permissions are the custody levels: `scan` (ushers) searches and checks in; `act` (check-in officer, camp coordinator) also sees who may collect (logged as a `collectors` access) and checks out; `view` (child safety officer, admins) also releases to an unlisted adult and undoes.
- **The parent is emailed after every check-in and check-out** (and camp arrival and departure), at each guardian's account email or the address given at the desk. A failed email never undoes the step; the officer sees what happened.
- A walk-in child still checked in after the edition's pick-up window ends (6pm when none is set), or from an earlier day, shows as **Late pick-up**. No alerts are sent.
- **Online only:** no offline queue (narrowing ADR-0006). The fallback is the printed list on the "Who is on site" tab.

**Not yet:** QR scanning (staff search by name or reference), offline queue, temporary leave from camp, late pick-up alerts, a dedicated device theme.
