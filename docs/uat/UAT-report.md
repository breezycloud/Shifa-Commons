# Historical Validation Snapshot (Pre-Fork Baseline)

> **Provenance note:** This report documents an earlier November 2026 baseline test pass captured under the pre-open-source working name (*Kora* / *HealthMarket*) prior to evolving the codebase into **Shifa Commons**. See the root [README](../../README.md) and [`benchmarks/red-flag-safety/SCORECARD.md`](../../benchmarks/red-flag-safety/SCORECARD.md) for current Shifa Commons test counts, sovereign AI/program features, and safety benchmarks.

First run on 3 November 2026, extended on 4 November with load, accessibility and security testing, and on 9 November with the design-fidelity pass (below). Everything ran on this machine against the real API: a throwaway database for the journeys (`healthmarket_uat`, fake payment gateway), the dev database with test keys for the real-money checks, web builds of all six apps in a browser, and the rider app on an Android system image.

## Baseline Snapshot Verdict

**Pre-open-source feature baseline verified end-to-end.** Every core flow worked end to end, access control held, and the money paths were verified against sandbox gateways. Eleven real bugs were found and fixed across the three days. For current self-hosted Shifa Commons deployments without commercial gateway keys, see `Payments:Gateway=program`, `Assistant:Provider=extractive`, and `docs/SELF-HOSTING.md`.

## What was run

| Layer | Result |
|---|---|
| Black-box API journeys (`docs/uat/uat_api.py`: customer, pharmacist, rider, doctor, lab and admin over real HTTP), on a brand-new database | **292 / 292 steps passed** |
| Backend automated tests | 77 unit, 31 architecture and 142 integration: **250 passed** |
| Flutter analyze and tests | analyze clean; **185 tests passed**, including 15 accessibility checks |
| Browser walkthrough of all six apps against live data | every screen loaded with correct, cross-consistent data |
| Real Paystack (your test keys, signed webhooks through ngrok) | payment, webhook, refund and ledger verified; payouts refused by Paystack (see below) |
| Rider app on Android (emulator, Google Play image) | online, background and locked-screen location, and going offline all verified; repeated on 9 November with the new design: sign-in, offered job ("Earn ₦800", distance updating live), foreground-service notification, a position every 10 s in the background and with the screen locked, and nothing after going offline |
| Production start-up (a real `Production` boot on a scratch database, migrations run as a separate step) | refuses development settings and says which; probes, closed CORS, no API docs or dev routes, security headers verified; two defects found and fixed (D10, D11) |
| Load test (`LOAD-TEST.md`) | 150 sign-ins at once, 150 people browsing, 100 buyers racing for 20 units, 80 customers paying at once, 60 riders reporting every second: **0 errors, nothing oversold** after three fixes; rerun on 9 November after the sign-in change, still 0 errors |
| Accessibility (`app/test/accessibility_test.dart`) | tap targets, screen-reader labels, text contrast and 200% text size on the main screens of all six apps: **15 / 15**, after two layout fixes |
| Security (`SECURITY-ASSESSMENT.md`) | 168 API operations swept for authentication and roles, tokens, uploads, injection, webhooks, dependencies, secrets: **31 / 31 checks**, after one fix |

API journey coverage by area:

| Area | Steps |
|---|---|
| Sign-in, session, profile, consent, dependants, NDPA export | 28 |
| Catalogue, search (typo and injection text), popular products, pharmacies | 11 |
| Delivery order: place, pay, return page, pharmacy, rider, hand-over code, earnings, payout | 42 |
| Cancellation, refunds, failed delivery (300 m rule) | 10 |
| Prescriptions: upload, review, approve, reject, prescription-only rule | 14 |
| Doctor consult: book, pay, chat, e-prescription, cancel | 20 |
| Lab: book, pay, collect, process, result upload and download | 17 |
| Admin: metrics, queues, approvals, suspension, reconciliation | 24 |
| Access control, input abuse, assistant emergency escalation, rate limiting | 19 |
| Onboarding: patient welcome, applicants' documents (pharmacy, doctor, rider), reviewer access and audit | 25 |
| Sending an application back, resubmitting, turning it down; the rider's bank account | 21 |
| Reopening, vendor payout accounts and subaccounts, name checks, suspension, patient cancel preview | 28 |
| Account deletion | 5 |

### What the real Paystack checks proved

- **Payment:** a ₦7,500 consult paid with a test card; Paystack's signed `charge.success` webhook arrived and the consult went to `confirmed` within a third of a second. The ledger posted three entries that balance: ₦7,500 into Paystack clearing, ₦6,000 to the doctor (80%), ₦1,500 commission (20%).
- **Refund:** the doctor cancelled that consult. The API asked Paystack for a full refund, Paystack answered `refund.pending` and later `refund.processed`, and the system moved the payment to `refunded` and reversed the ledger exactly: all three accounts net to zero.
- **Return page:** `/api/v1/payments/return` shows "Payment received" / "Confirming…" / "did not go through" and, if the webhook is late, asks Paystack itself.
- **Rider payout:** Paystack **refused** the transfer with "You cannot initiate third party payouts as a starter business". The system behaved correctly: the payout is recorded as `failed` with that reason, the rider's ₦800 stays owed, nothing is marked paid. Paystack must upgrade the account before in-app payouts can work.

### What the Android check proved

On a headless Google Play emulator, the rider app signed in with keystrokes only, went online, and started its foreground location service with the ongoing notification. With the app in the background the server received a fresh position every 10 to 20 seconds and followed the GPS from Wuse to Jabi. With the screen locked it kept reporting (Garki). Going offline stopped the reports and the service. (An earlier emulator run failed because Google Play services crash-looped on that image, which is not an app problem; a clean image fixed it.)

## Defects found

| # | Severity | Finding | Status |
|---|---|---|---|
| D1 | Medium | Saving a profile with an email another account already uses returned a 500. | **Fixed**: 409 `email_in_use`, regression test, checked in the browser |
| D2 | Low | After "Send code" the code field wasn't focused. | **Fixed**: both fields autofocus; sign-in needs no clicks on web and Android |
| D3 | **High** | Against real Paystack: a checkout opened but not yet paid is reported as "abandoned", and the reconciler treated that as a definite failure. A customer who then paid would have been charged with the order never confirmed. | **Fixed**: "abandoned" stays pending, a verified success always overrides a stale `failed`; 3 regression tests; the fake gateway now behaves like the real one |
| D4 | Medium | The emergency detector's patterns have a 100 ms timeout. Under heavy load two timed out and threw, so an emergency message could get an error instead of advice. | **Fixed**: a timeout counts as a match |
| D5 | **High** | Load test: placing and paying an order with 80 people at once stalled for 15 s and failed. Three code paths held one database connection while waiting for another, so under load every connection waited on one that none could free | **Fixed**; the same test now finishes with no errors in about 2 s |
| D6 | Medium | Load test: the database ran out of connections at 150 users and some requests failed with a 500 | **Fixed**: per-instance pool cap, and `503` with `Retry-After` instead of `500` |
| D7 | Medium | Load test: anonymous reads were limited to 1 request a second per IP, which would throttle real users behind one mobile carrier address | **Fixed**: signed-in people get their own limit; the anonymous per-IP limit is five times larger |
| D8 | Medium | Security sweep: `POST /auth/token/refresh` and `/auth/logout` with an empty body returned a 500 to anyone | **Fixed**: 400, regression test |
| D10 | Medium | Production boot check: if the SMS provider is slow or down, asking for a sign-in code returned a bare 500 after 15 s, and the unsent code still counted: the person was locked out by the 60 s resend cool-down and lost one of five hourly attempts for a text they never got | **Fixed**: a failed text is forgotten, the API answers `503 sms_unavailable` ("We could not send your code just now. Please try again in a moment.") and the person can ask again at once; integration test |
| D11 | Low | Production boot check: a missing database connection string failed with a raw stack trace, not the "Refusing to start in Production" list; the start-up guard had no tests at all | **Fixed**: the guard names it; 10 tests cover every guarded setting |
| D9 | Low | Accessibility: the doctor's consult list and the patient's doctors list overflowed when the phone's text size was set to 200% | **Fixed**: the layout stacks when text is enlarged |

## Gaps closed during the UAT

| Was | Now |
|---|---|
| Patient app had no profile, health profile, dependants, consent, data export or account deletion screens | Built and checked live: Your details, Health profile (stored encrypted), People you care for (add and remove), Privacy and data. Added `GET /me/consents` and `DELETE /me/dependants/{id}` |
| Payment callback URL pointed at a page that did not exist | Built the return pages for payments and bank approvals |
| Doctor and lab apps had no earnings screen | Earnings tab added to both (the lab's is owner-only) |
| Pharmacy Team screen listed one person twice | One row per person with all roles; removing someone removes every role |
| Operations console stacked cards in one narrow column on a phone | Cards share the width: two to a row on a phone |
| A dependant was stored but not used | Booking a consult or lab test and checking out an order ask "Who is this for?". The doctor, lab or pharmacist sees "Chidi Okonkwo, child, 8 yrs"; the API checks ownership and keeps the label even if the person is removed; included in the data export and erased with the account |
| Prescription uploads could not be made for a dependant | The upload asks "Who is this for?"; the pharmacist's queue and the patient's list show "Chidi Okonkwo, child, 8 yrs"; ownership is checked by the API, the label is kept if the person is removed, and it is in the data export and erased with the account (migration `0027`, integration test) |
| Load, accessibility and security testing not done | Done: `LOAD-TEST.md`, `app/test/accessibility_test.dart`, `SECURITY-ASSESSMENT.md`; see the defects above |
| Saved cards and refills untested against Paystack | **Verified end to end against real Paystack:** a card paid with "save card" was saved (Visa ending 4081; the app never receives the authorization code), a monthly refill plan was made on it, and the refill worker charged it with no one present: order `placed`, payment `succeeded` through Paystack (₦2,322.50; Paystack confirms it independently), ledger balanced (pharmacy ₦1,350, commission ₦150, delivery ₦800, service fee ₦22.50), "Your refill is paid" SMS sent, next run set a month on. The Direct Debit mandate request also works in test mode and returns a real bank-approval link. Script: `docs/uat/real_paystack_cards.py` |

## Onboarding

Added on 9 November for all five kinds of user.

| Who | What they get now |
|---|---|
| **Patients** | A four-step welcome the first time an account is created: what Kora does and a name, a delivery address, two privacy choices (assistant and marketing, both off until switched on), then notification permission. Every step can be skipped; it is shown once and never to existing accounts or to accounts operations creates. The notification prompt moved from sign-in into the welcome. |
| **Pharmacies, labs, doctors** | An intro that says what to have ready, the application form, then an application screen with a Details / Documents / Review stepper, the documents asked for (what each one is), and what happens next. After "Send application" the app opens that screen by itself. Each application shows "Documents 1 of 2" on the landing page. After approval a "Get your pharmacy / lab ready" checklist (stock or tests, team) or "Open your diary" (hours) sits on the first screen until done. |
| **Riders** | A three-page first-run guide (how a delivery goes, why location is shared and when, how pay works), a "Finish your profile" prompt until ID and driving licence are sent, and an explanation before the first time they go online, ahead of the system's own permission prompt. |
| **Operations** | Each approval card and each rider shows the documents sent and which are missing. Opening a document is written to the audit log. |

How documents are kept: one table (`platform.applicant_document`), the file in the encrypted file store, JPEG/PNG/PDF only (checked from the file's own bytes, not its name), 10 MB each, 12 per applicant. Only the applicant and the reviewer can reach them. A doctor's or rider's documents are deleted when they delete their account and appear in their data export; a pharmacy's or lab's business licences stay with the business, detached from the person.

### Sending an application back, and rider bank details

Added later on 9 November.

- **Reviewer.** Each approval card now has **Approve**, **Request changes** and **Turn down**. Sending back needs a reason (up to 500 characters) and can point at particular documents; turning down needs a reason. The queue can be filtered by To verify, Changes requested, Live, Suspended and Not approved. Every decision is kept in `platform.application_review`, audited, and shown on the card as the reviewer's note.
- **Applicant.** The pharmacy, lab and doctor apps show "Needs changes" or "Not approved" on the landing page, then the reviewer's reason on the application screen, with the asked-for documents marked "Reviewer asked for this". While an application is pending or sent back they can **edit their details** and press **Send for review again**; a turned-down application is closed (the licence number stays taken) and says to contact support.
- **A defect this closed.** Approving never told the applicant anything, although the screen said "we will text you". Approval, sent-back and turned-down now each send an SMS (and push) through the `ApplicationReviewed` event.
- **Rider bank account.** The rider picks a bank, types a 10-digit account number and the bank (Paystack) is asked who owns it; the rider confirms the name before it is saved, and the name is checked again at save time. The number is encrypted; only the bank and last four digits are ever shown again. A name that shares no word with the rider's profile name is saved but flagged for operations ("name differs"), because a relative's account is legitimate. Checks are limited to 5 an hour per rider. The saved account becomes the rider's payout recipient; operations no longer paste a recipient code. Paystack's refusal of transfers for a starter business (F1) still applies: creating a recipient works, paying does not yet.
- **Found while verifying.** The operations doctor queue returned a server error once a doctor had been sent back (a missing column in the query); fixed and now covered by an integration test. The journeys also caught my own mistake in the resubmit route used by the test script, not the app.

Checked in the browser: the doctor application end to end (sent back, reason shown, "Reviewer asked for this", details prefilled, a real file chosen through the browser's file input and stored, resubmitted, "Under review"); the lab application and its document buttons ("Send MLSCN laboratory licence", no longer lower-cased); the operations Request-changes dialog and filters; the rider's bank screen from adding an account through to the saved, masked view. The pharmacy and the partner app share the same screens and are covered by automated tests, not a separate browser run.

### Payouts, reopening and suspension (the gaps found in the review)

- **Vendor payout accounts, automated with Paystack's Subaccount API.** A pharmacy, lab or doctor enters their bank account in their app (Earnings card, and an item in the get-started checklist). The API asks Paystack who owns it, the owner confirms the name, and the API creates the split subaccount (`POST /subaccount`; `PUT /subaccount/{code}` when the account changes or is removed) and stores its code where payments read it. The number is encrypted, only the last four digits come back. Nobody pastes subaccount codes any more; the approval dialog no longer asks.
- **Name differs?** A name that shares nothing with the business or its owner is saved but **held**: payments settle to Kora until operations presses "Accept account name". The same for riders, whose payouts are refused (`name_unconfirmed`) until accepted. The match now ignores case, accents, titles and company words, and accepts initials and one-letter spelling differences ("Mohammed" / "Mohamed").
- **Reopen.** Operations can reopen a turned-down application with a note; the applicant is texted, sees it as "Changes requested" and can fix and resubmit. Audited. (A licence number is still not reusable by a new account.)
- **Suspension is immediate** for riders, pharmacy and lab staff, doctors and admins: the API checks the account on every request, remembered for 30 seconds, and clears it when you suspend from the console. Patients' tokens still lapse within 15 minutes.
- **Found while checking consults:** a patient was not told what they would be refunded until after cancelling. They now see the exact amount (or that there is none) before they confirm. Notification preferences: the only preference stored is the marketing choice from the welcome; nothing sends marketing yet, so there is nothing to honour. There are no per-channel (SMS or push) switches; that is a gap if you want them.

Browser check: a newly approved doctor sees the "Add your payout account" checklist item, picks a bank, enters a number, sees the bank's name for the account, saves, and the subaccount code appears on the doctor's record. Not browser-tested: the same flow in the pharmacy and lab apps (they share the screen and are covered by tests), and the real Paystack subaccount call (it ran against the built-in fake gateway; the request follows Paystack's published reference, but has not been sent to Paystack).

### Notification settings, real Paystack, and Android

- **Notification settings.** Profile → Notifications: push on or off, and text messages for everything that matters (the default, as before), only what matters, or none. Sign-in codes are always sent. The choice is stored, part of the data export and erased with the account. Offers and news remain a separate consent. Tested end to end (an application decision is texted to someone on "important only" and not to someone on "off").
- **Real Paystack (test mode).** The bank list (292 banks) and the account-name lookup work through our API. **Creating a subaccount is refused by Paystack for this account** (`Sorry, We cannot add subaccount at the moment`; an invalid account gives a different, validation error, and listing subaccounts works). It looks like the same starter-business limit that blocks transfers. The API now reports it as `503 payout_setup_unavailable` with a plain message, nothing breaks, and the vendor's money is held by Kora meanwhile. The full create/update path therefore has only been proven against the fake gateway until Paystack enables subaccounts.
- **Pharmacy and lab apps in the browser.** Both show the three-item get-started checklist, take a bank and number, name the account holder, save, and the subaccount code lands on the pharmacy and the lab.
- **Rider on a real Android build (emulator).** The sign-in, the first-run guide, the location explainer, and going online worked on Android. The app showed a clear message when no GPS fix arrived in time and stayed offline, then went online once a fix arrived. While online the system shows the ongoing foreground-service notification. With the app in the background and the screen off, the phone's position kept reaching the API (4 more positions in about 36 seconds). Not tested: a physical phone, real roads, battery use, or iOS.

### Flutterwave, and the platform admin's payment-provider switch

- **Two providers.** The API can take payments and pay out through Paystack or Flutterwave (API v3, built from Flutterwave's published documentation). Both can be configured at once. **The platform admin chooses which is on**, in the console under Payments → Provider (finance staff cannot see it). The choice is stored in the database, follows on every API instance within about 10 seconds, and is audited. The console says what a switch leaves behind before it is confirmed.
- **Money in motion stays put.** Every payment, refund, saved card, mandate and payout transfer remembers the provider it belongs to and is always handled by that provider, so a switch cannot strand or double anything: open checkouts finish on their provider, refunds go back through the provider that took the money, a payout transfer is looked up (never sent twice) where it started, and each provider's webhook is always checked by its own rule (Flutterwave's `verif-hash` secret, Paystack's HMAC), whichever is on. Daily reconciliation checks both providers.
- **What a switch changes for people:** saved cards belong to a provider (customers save a card again for refills); bank direct debit exists only with Paystack; vendors' split accounts belong to a provider (a **Re-link vendors** button recreates them at the new provider from the encrypted account the vendor already confirmed, until then their payments are held by Kora); a rider whose bank account was saved for the old provider is shown "Add your bank account" again.
- **Flutterwave differences handled:** amounts in naira, refunds by Flutterwave's numeric transaction id (minimum ₦100), payouts to a bank and account number (the number stays encrypted; the rider row keeps an opaque code), commission as a flat split on the vendor's subaccount (`RS_…`), saved-card refills by token (the customer authenticates unless Flutterwave enables NOAUTH for the account).
- **API keys are managed by the platform admin in the console** (Payments → Provider → API keys), not only in server settings. Each key is checked with the provider before it is saved (a rejected key or an unreachable provider saves nothing), stored encrypted, shown only as its last four characters and its mode (test or live), used by the very next call, and audited. Flutterwave's webhook secret hash is entered with its key (a *Generate* button makes a random one). Removing saved keys falls back to the server's settings; the provider that is on cannot lose its last keys. The API now starts with no payment keys at all and says "not set up" clearly until the admin adds them.
- **Tested** with canned answers shaped like Flutterwave's documentation (27 tests) and a two-provider API test (5 tests covering the switch, routing by record, both webhooks, re-linking and riders). **Not tested against Flutterwave's real servers**: this needs your Flutterwave test keys (the sandbox needs a real account and, for transfers, a whitelisted IP). When you have them, set `Payments__FlutterwaveSecretKey` and `Payments__FlutterwaveWebhookHash`, switch in the console, and run one small payment, one refund and one test payout (a reference ending `_PMCK` succeeds in test mode). Runbook: `docs/payments/SWITCHING.md`.

### Text messages, video and the assistant are set up by the platform admin

Termii (texts), Daily (video) and Claude (assistant) are set up in the console under **Integrations**, like the payment keys: values stored encrypted, secrets shown only by their last four characters, each set of settings checked with the service before saving (Termii answers with its credit; Daily and Anthropic with a harmless read), used by the very next text, room or question, audited without the value, and removable (the server's own settings, if any, are used again). The API now starts with none of them: with no Termii settings a development server logs texts and a production server fails each send honestly; with no Daily key there is no video option for patients; with no Claude key the assistant says it cannot answer. Tested end to end (7 API tests and 5 app tests): saving, rejection, encryption, the very next call using the new value, fallback to the server's settings, and the console being admin-only. **Not tested against the real services**: that needs your Termii, Daily and Claude keys (enter them in the console and use *Check connection*). Firebase push keys are still set in the server's configuration.

### Video consults: built-in call or Daily, chosen by the platform admin

Video consults now run on Daily or on Kora's own built-in call (Integrations → Video consults). The built-in call is direct and encrypted between the patient's and the doctor's app, sound first, with a picture that follows the network down to sound only and back (`docs/video/BUILT-IN.md`). A consult stays on the service its call started on.

- Tested by 3 API tests (the choice and its lock per consult, the relay checked with its secret before saving and short-lived personal relay passwords, set-up messages passing only between the two participants), 15 app tests (the data-saving ladder, the sound settings, the call screen, the admin's choice) and 6 journey steps.
- **Proven between two real browsers** through the running API (`video_call_prep.py`, `video_call_check.mjs`, 11 checks): both connect and see each other, data stays inside the cap, switching to sound only is seen by the other side, one side vanishing is noticed, and coming back resumes the call.
- **Not yet verified**: on physical Android and iOS phones, on real mobile networks, and through a relay on a public server. Through a real coturn on this machine (forced relay-only) the two-browser call passes all 11 checks, and the console's relay check accepts the right secret and refuses a wrong one.

Not done, by decision: a pharmacy that also runs a laboratory still has to apply twice, once in each app.

## Open findings

| # | Severity | Finding | Next step |
|---|---|---|---|
| F1 | **High (launch blocker)** | In-app rider payouts need Paystack Transfers, which Paystack refuses for a starter business | Complete Paystack business verification, then re-test a payout |
| F2 | Medium | Termii (SMS), Daily (video) and Claude (assistant answers) keys have not been supplied, so those paths ran only on stubs. Firebase push has credentials on the API but no delivery test to a device | Supply test keys and run the live checks |
| F3 | Medium | iOS is untested (no Xcode on this machine) | Build and run the Patient and Rider flavors in Xcode |
| F4 | Low | An access token issued before a suspension or account deletion works for up to 15 minutes. Sign-in and refresh are blocked at once. Documented behaviour | Accept, or check account status per request |
| F5 | Low | The "Back to Kora" button on the return pages needs `Payments__ReturnAppUrl`, which needs an app link the apps don't register yet | Register an app link, then set it |
| F8 | Info | A refill can be charged up to 15 minutes later than it is due when the reminder job is holding the plan's database row at the instant the charger looks (the charger skips locked rows and picks the plan up on its next 15-minute pass). Seen in testing; it corrects itself | Accept |
| F7 | Medium | An independent penetration test has not been done. `SECURITY-ASSESSMENT.md` is the checklist to give them | Commission one before launch |

## Not covered

- Completing a bank mandate (Direct Debit): the request works, but approving it needs a person at their bank's page; and a declined card, an expired card and a price increase on a refill against real Paystack.
- Load testing against separate machines for the API and database, over hours rather than minutes; screen-reader testing on real devices (the automated checks are not a substitute); an independent penetration test.
- Production deployment checks that need real infrastructure: forwarded headers behind a load balancer, the SignalR backplane across replicas, backups and key escrow, S3 storage, and real provider keys (see `backend/docs/PRODUCTION.md`). What could be checked on one machine was (see the table above).

## How to re-run

See `docs/uat/README.md`. In short: create a scratch database, start the API with `Payments__Gateway=fake` on port 5181, then run `python3 docs/uat/uat_api.py`. Web builds of the six apps come from `docs/uat/build_web.sh`; serve them with `docs/uat/spa_server.py`.

A handful of journey steps use `psql` against the scratch database to set up state the API cannot (a consult's start time, a rider's payout account, stock levels); they are marked `SETUP`. Use a fresh database for a clean record.
