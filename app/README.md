# Shifa app (Flutter)

Customer app for the Shifa healthcare marketplace. One codebase serves phone, tablet and desktop/web.
Brand: **Shifa** (Shifa Emerald & Warm Bronze palette in `lib/core/theme/tokens.dart`). The bundle id (`com.healthmarket`) remains configurable per store setup.

## Run

Start the API first (see `../backend/README.md`), then:

```bash
flutter pub get
flutter run --dart-define=API_BASE_URL=http://localhost:5180
```

For the web build: `flutter run -d chrome --dart-define=API_BASE_URL=http://localhost:5180`.
An Android emulator reaches the host machine at `http://10.0.2.2:5180`.

| dart-define    | Default                 | Purpose                    |
|----------------|-------------------------|----------------------------|
| `API_BASE_URL` | `http://localhost:5180` | Backend origin             |
| `BRAND_NAME`   | `Shifa`                 | Confirmed brand name       |
| `MAP_TILE_URL` | OpenStreetMap tiles     | Map tiles for delivery tracking. OSM is for development only; set a commercial provider (MapTiler, Mapbox, Stadia) before release |
| `MAP_ATTRIBUTION` | `© OpenStreetMap contributors` | Attribution shown on the map; match it to the tile provider |

Push notifications are off unless the `FIREBASE_*` settings below are passed (see "Push notifications").

With the backend in Development, the sign-in code is the dev OTP from the API's config, and checkout
payments and bank mandates go to the dev gateway. The app completes them automatically in debug builds only.

## Pharmacy partner app

The same project builds a second app for pharmacies (`lib/main_partner.dart`, code in `lib/partner/`). It
shares the API client, sign-in, theme and widgets, with its own navigation:

```bash
flutter run -t lib/main_partner.dart --dart-define=API_BASE_URL=http://localhost:5180
flutter build web -t lib/main_partner.dart -o build/web_partner
```

- Orders: new, in progress and ready lanes (tabs on phones). Accept or reject with a reason, prepare,
  mark ready, and hand over pickups with the customer's 4-digit code.
- Prescriptions: the queue, then a review screen with the upload beside a form for the prescriber,
  dates, refills and each item, matched to catalogue products. Pharmacists and owners approve, reject
  or ask for a clearer copy; staff can only view.
- Stock: prices, stock levels and expiry, with low-stock, out-of-stock and expiring filters. Products are
  added from the full catalogue.
- Owner only: earnings (ledger statement for a date range) and team (add or remove pharmacists and staff by phone).
- New partners apply in the app. After an admin approves, "Check my application again" refreshes the
  session so the new owner role works without signing out.

Serve it on a different origin from the patient app: both keep the session in browser storage. Locally
the API allows `http://localhost:8081` for it.

## Rider app

A third entry point (`lib/main_rider.dart`, code in `lib/rider/`), built for a phone:

```bash
flutter run -t lib/main_rider.dart --dart-define=API_BASE_URL=http://localhost:5180
flutter build web -t lib/main_rider.dart -o build/web_rider
```

- Go online or offline. While online it sends the rider's position every 10 s, tagged with the job being
  carried, so the customer's tracking map moves. It resumes automatically if the app restarts mid-shift.
- Jobs within 5 km show the pharmacy, distance to pickup, trip length and whether a cold box is needed
  (cold-chain jobs only go to riders with one).
- The current job: a map, collect at the pharmacy (address, call, directions), then deliver (address,
  landmark, call the customer, directions) and enter the customer's 4-digit code. It shows wrong
  attempts; the API locks the handover after 5.
- History with today's and this week's deliveries and distance.
- "Could not deliver?" after collecting: customer not reachable, refused, wrong address, or other (wrong
  address and other need a note). Except for wrong address, the API only accepts it within 300 m of the
  drop-off, using the rider's last position from the last 10 minutes. The rider then sees "Return … to
  <pharmacy>" (from the server, so it survives restarts) until the pharmacy taps "Received back".

Job alerts: when a delivery job opens (the pharmacy marks an order ready, or a failed delivery is sent
again), riders who could take it get a push: "Pickup at <pharmacy>, 1.2 km from you." That means
online, seen in the last 10 minutes, within 5 km of the pharmacy, with a cold box if the job needs one,
and not already carrying a job. At most the nearest 20 are alerted. Alerts are push only (never SMS),
so a rider who has not allowed notifications still sees jobs in the list, which refreshes every 10 s.

Background location: while online on a phone the position keeps flowing with the screen off or another app
in front (`riderStreamSettings` in `lib/rider/rider_location.dart`).
- Android: a foreground service of type location with an ongoing notification ("you are online"), which the
  system requires. The manifest adds `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_LOCATION` and
  `POST_NOTIFICATIONS`. Starting it needs the app in front, which it is when the rider taps the switch.
- iOS: the `location` background mode, updates that never pause themselves, and the blue location indicator.
  Only "while using" permission is asked for; the indicator is what lets updates continue.
- A browser tab does not keep sharing, and the screen says so. Going offline, or signing out, stops the
  service. If the app is killed while online, the API stops showing the rider after 10 minutes without a ping.
- Not verified on a device: this machine has no Android SDK, and the behaviour needs a real phone. Test it by
  going online, locking the screen for a few minutes while moving, and checking the customer's map.
- The manifest and Info.plist are shared by all six apps, so the patient app also declares background
  location. The application ids are separate (see Push notifications); the permission list is still shared.

Pay: each completed delivery earns the rider their share of the delivery fee (100% by default), and a delivery
reported as failed earns half of it, because the rider made the trip and brings the package back. Job offers
show "Earn ₦X" (the rider's share, not the customer's fee). The Earnings tab shows what is owed, what was paid
out with its reference, and each delivery or return trip behind it for the last 30 days. Finance sends a
payout from the operations console (Rider pay). Paystack transfers it to the rider's recipient code, and the
rider gets a push and an SMS only after Paystack confirms it. Tapping the push opens the Earnings tab.

Riders are registered by an admin (`POST /admin/riders`) and sign in with that number. Locally the API
allows `http://localhost:8082` for the rider web build.

Not built yet:
- The hour at which to remind a customer before an unanswered failed delivery is cancelled. Set
  `Orders:FailedDeliveryReminderLeadHours` to a whole number greater than 0 and less than
  `Orders:FailedDeliveryReplyHours` (48 unless changed). Until that is set, no reminder is sent. The
  failure text, the "choose by" time, and cancellation at the end of the window are unchanged.

## Doctor app

A fifth entry point (`lib/main_doctor.dart`, code in `lib/doctor/`), for registered doctors on a phone or laptop:

```bash
flutter run -t lib/main_doctor.dart --dart-define=API_BASE_URL=http://localhost:5180
flutter build web -t lib/main_doctor.dart -o build/web_doctor
```

- Sign in with the number the doctor is registered under. After approval the app swaps its access token once
  to pick up the doctor role. A new doctor applies in the app (name, specialty, MDCN folio, languages, fee); an
  admin verifies the folio in the operations console before patients can book.
- Consults: today, the next 14 days, or the last 14, re-read every 30 s. Each consult shows the patient, time,
  how (chat, video or in person) and the reason they gave.
- A consult: Start (from 10 minutes before), Join video call (Daily, when the API has it configured), Open chat,
  Complete with private notes, Patient did not join (after 15 minutes, no refund), Cancel (needs a reason; the
  patient is refunded in full). The API's own messages explain anything refused, such as "too early".
- Prescribe: free-text medicines with how to take them and quantity, valid for 7 to 180 days, 0 to 12 refills.
  It is usable at any pharmacy at once.
- Hours: the weekly template in Abuja time (day, from, until, slot length). It will not save overlapping or
  too-short windows; bookings already made are kept.
- Booking and reminder notifications open the consult list when push is set up. Locally the API allows
  `http://localhost:8084` for the doctor web build.

- Earnings tab: what the platform owes the doctor for a date range (consult fees after commission, less
  refunds), with each entry (`GET /partner/doctor/{id}/earnings?from=&to=`, Abuja dates, at most a year). The
  same figures are on the admin statement.
- Not built yet: choosing catalogue products when prescribing (items are written as text and matched by the pharmacist).

## Lab app

A sixth entry point (`lib/main_lab.dart`, code in `lib/lab/`), for lab staff:

```bash
flutter run -t lib/main_lab.dart --dart-define=API_BASE_URL=http://localhost:5180
flutter build web -t lib/main_lab.dart -o build/web_lab
```

- Same sign-in and approval flow as the other partner apps. Applying needs the MLSCN licence and the lab's pin
  on the map (stand inside the lab and tap "Use my location").
- Bookings: one Abuja day at a time (arrows, "Today"), re-read every 30 s. Each booking shows the time window,
  patient, tests, and for home collection the address. Buttons follow the booking: Assign collector (home
  bookings), Sample collected, Start processing, Upload result (PDF, JPEG or PNG up to 10 MB; the patient is
  notified once, and more files can be added).
- Tests: the whole catalogue including tests switched off, with add, edit and an on/off switch per test. Price
  changes apply to new bookings only.
- Team (owner only): add staff and sample collectors by phone number, and remove them. The owner cannot
  be removed. Locally the API allows `http://localhost:8085` for the lab web build.

- Earnings tab (owner only): bookings after commission, less refunds, for a date range.

Not built yet: notifications to lab staff (the API sends none).

## Operations console

A fourth entry point (`lib/main_admin.dart`, code in `lib/admin/`) for the operations team, built for a desktop
browser (a drawer replaces the side rail under 900 px):

```bash
flutter run -d chrome -t lib/main_admin.dart --dart-define=API_BASE_URL=http://localhost:5180
flutter build web -t lib/main_admin.dart -o build/web_admin
```

- Overview: today's orders, GMV and commission, and counts of everything waiting (applications, disputes,
  failed refunds, reconciliation issues, failed events, packages coming back), each linking to its page.
- Support: find an order by the reference customers see (`#9EC089`) or a phone number, then one page with
  the customer, pharmacy, items, timeline (who did what), delivery (rider, failure reason and distance),
  payments, refunds and dispute.
- Approvals: pharmacies, doctors and labs with the details to check against the CAC, PCN, MDCN or MLSCN
  registers. Approving needs a ticked confirmation of those checks, then an optional Paystack subaccount.
  Live partners can be suspended and reinstated.
- Riders (register, suspend), Disputes (refund with a note to the customer, or close), People (search
  accounts, give or remove staff roles, suspend). You cannot remove your own admin role.
- **Payments**: refunds by state (retry failed ones), failed webhooks (retry), reconciliation issues
  (resolve with a note), "Check a day" to re-run reconciliation, program **Vouchers** (create/deactivate NGO subsidy codes), and **Provider** switching (`program`, Paystack, Flutterwave). Statements per pharmacy, doctor or lab.
- **Knowledge & Safety** (`admin` and `clinical_reviewer`): curate draft/approved/retired knowledge guides, inspect patient unhelpful feedback, red-flag emergency triggers, and `SafetyOutputGuard` blocks, and review the deterministic multilingual red-flag rule catalog (`en`, `pcm`, `ha`, `yo`, `ig`).
- **Rider pay** (`admin` and `finance`): every rider who has earned, owed first. In card-processor deployments (`paystack`/`flutterwave`), "Record payout" initiates a payout transfer and marks it paid only after confirmation; in `program` mode, disbursements are coordinated offline.
- **System**: platform events that failed after their retries, with a retry button.

`admin` sees everything; `finance` sees Payments, Statements and Rider pay; `clinical_reviewer` sees Knowledge & Safety; other accounts are turned away.
Locally the API allows `http://localhost:8085` for the console web build. The seeded dev admin is
`+2348000000001` (OTP `123456` in development when `Deployment:DemoMode=true`).

## Push notifications

The patient, pharmacy and rider apps use Firebase Cloud Messaging (`lib/core/push/push.dart`). After sign-in
the app asks for permission and registers the device (`POST /me/devices`); sign-out removes it first
(`DELETE /me/devices/{token}`), so the next person on a shared phone does not get those messages. The
API sends push where a device is registered, and SMS when there is none or the message is critical
(payments, prescriptions, cancellations).

Tapping a notification opens what it is about: the order, prescription list, refills, consult or chat,
or lab booking in the patient app; that pharmacy's order board in the partner app; the Jobs tab, with
offers re-read, in the rider app. A message that
arrives while the app is open shows as a bar with "Open". A notification that launched the app opens
once the session is restored. One received while signed out waits until sign-in.

Turn it on with one Firebase project shared with the API (`Notifications:FcmServiceAccountJson`):

| dart-define | From the Firebase console |
|---|---|
| `FIREBASE_API_KEY`, `FIREBASE_SENDER_ID`, `FIREBASE_PROJECT_ID` | Project settings |
| `FIREBASE_APP_ID` | The registered app for this platform (Android, iOS and web each have their own) |
| `FIREBASE_VAPID_KEY` | Cloud Messaging > Web push certificates (web builds only) |

Keep them in a JSON file per platform and pass `--dart-define-from-file=firebase.android.json`. No
`google-services.json` or Gradle plugin is needed: the options come from these settings.

Each platform also needs:
- Android: nothing more. Android 13+ shows the system permission prompt.
- iOS: an APNs key uploaded to Firebase, and in Xcode the Push Notifications capability and Background
  Modes > Remote notifications. This needs the Apple developer team, so it is not set up here.
- Web: copy `web/firebase-config.example.js` to `web/firebase-config.js` with the same values.
  `web/firebase-messaging-sw.js` shows notifications while no tab is in front. A click focuses or opens
  the app, but does not go to a specific screen.

Limits:
- Each app has its own id, so they can be installed side by side. Android takes it from the entry file
  (`flutter build apk -t lib/main_rider.dart`). iOS takes it from a flavor (`flutter build ios --flavor rider -t lib/main_rider.dart`).
  A build with no target and no flavor stays `com.healthmarket.healthmarket`.

  | App | Entry | Id |
  |---|---|---|
  | Patient | `lib/main.dart` | `com.healthmarket.healthmarket` |
  | Pharmacy | `lib/main_partner.dart` | `com.healthmarket.partner` |
  | Rider | `lib/main_rider.dart` | `com.healthmarket.rider` |
  | Admin | `lib/main_admin.dart` | `com.healthmarket.admin` |
  | Doctor | `lib/main_doctor.dart` | `com.healthmarket.doctor` |
  | Lab | `lib/main_lab.dart` | `com.healthmarket.lab` |

  Each app also has its own name on the home screen (Shifa, Shifa Pharmacy, Shifa Rider, Shifa Admin, Shifa Doctor,
  Shifa Lab; `appLabels` in `android/app/build.gradle.kts`, `APP_DISPLAY_NAME` per iOS flavor). Only the rider
  app declares background location: on Android the foreground-service permissions, on iOS the location
  background mode (`ios/Runner/Info-Rider.plist`; the other flavors use `Info.plist`).

  iOS flavors are Patient, Partner, Rider, Admin, Doctor and Lab. Each new id needs its own Apple App ID
  and provisioning profile before a device or store build; signing in the project is still automatic and
  no team is set. Android release builds still use the debug keystore. No Firebase native config files
  are in the project.
- The admin console doesn't register, because the API sends it nothing.
- If a session expires, as opposed to signing out, the device stays registered to that account. It
  moves to whoever signs in next on that device.


```bash
flutter analyze
flutter test
```

## Profile and privacy (patient app)

Profile has four account screens (`lib/features/profile/`):

| Screen | What it does | API |
|---|---|---|
| Your details | Name, email, date of birth, sex. An email another account uses is explained, not an error page | `PUT /me` |
| Health profile | Allergies, conditions, medicines, blood group, genotype. Stored encrypted; only the patient reads it back | `GET/PUT /me/health-profile` |
| People you care for | Add a child, parent or partner | `GET/POST /me/dependants` |
| Privacy and data | Switches for letting the assistant use the health profile and for marketing messages (both off until switched on); **Download my data** (a JSON file); **Delete my account** (type `DELETE`; an order or consult still in progress blocks it and says why) | `GET/POST /me/consents`, `GET /me/data-export`, `POST /me/delete-account` |

Saved addresses and people you care for can be removed (`DELETE /me/addresses/{id}`, `DELETE /me/dependants/{id}`). Choices are recorded as history, so the screen
shows the latest choice for each purpose. The assistant sees the health profile only while its switch
is on.

Who it is for: when someone is on the list, booking a consult or lab test and checking out an order ask "Who is this for?" (Me, or a person). The doctor, lab or pharmacist then sees "Chidi Okonkwo, child, 8 yrs" next to the booking (`dependantId` on `POST /consults`, `/lab-bookings`, `/orders`; the API checks the person belongs to the caller and keeps the label on the booking even if the person is removed later). Nothing is asked until someone has been added.

Not built: prescriptions uploaded for a dependant
or booking.

## Layout

- `lib/core`: config, theme tokens, API client (token refresh, idempotency keys, ProblemDetails errors), auth, models, shared widgets.
- `lib/features`: home, catalogue (search, product), checkout, prescriptions, orders (with live delivery tracking), refills, consults (doctors, booking, chat, video), labs (tests, booking, results), assistant, profile.
- `lib/core/payments.dart`: one payment path for orders, consults and lab bookings; `lib/core/polling.dart` re-reads status every 3 s while a payment confirms.
- `lib/core/realtime/hub_client.dart`: a small SignalR client (JSON protocol over WebSocket) for the API hubs: rider positions (`/hubs/tracking`) and consult chat (`/hubs/consult`). It reconnects with backoff; screens still poll the REST endpoints as the source of truth.
- `lib/shell`: responsive shell. Under 600 px it shows a bottom bar with a scan button, from 600 to 999 px a navigation rail, and from 1000 px a sidebar.
- `lib/router.dart`: go_router with an auth redirect.

## Other notes

Every app the API needs now exists; the gaps are listed under each one. Push notifications cover the patient, pharmacy, rider and doctor apps.

Video consults appear only when the API has Daily configured (`Consultations:VideoEnabled`); the app then opens the
Daily call page in the browser with the patient's meeting token.
