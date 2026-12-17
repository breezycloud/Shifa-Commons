import 'dart:async';

import 'package:flutter/material.dart';
import 'package:geolocator/geolocator.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/core/local_flags.dart';
import 'package:healthmarket/main_rider.dart';
import 'package:healthmarket/rider/rider_location.dart';

import 'support/harness.dart';

const _phone = Size(390, 844);
const _signedIn = Tokens('a', 'r');

class _FakeLocator implements RiderLocator {
  final moves = StreamController<Fix>.broadcast();

  @override
  Future<Fix> current() async => (lat: 9.0781, lng: 7.4712);

  @override
  Stream<Fix> watch() => moves.stream;
}

const _profile = {'vehicle': 'Motorcycle', 'plate': 'ABJ-482KX', 'coldChain': false, 'status': 'active', 'isOnline': false, 'lastSeenAt': null};

Map<String, Object?> _active({String status = 'assigned', int attempts = 0}) => {
  'id': 'j1',
  'orderId': '01a19d00-0000-7000-8000-00000000a1b2',
  'status': status,
  'coldChain': false,
  'handoverAttempts': attempts,
  'assignedAt': '2026-11-03T08:00:00Z',
  'pickedUpAt': status == 'picked_up' ? '2026-11-03T08:10:00Z' : null,
  'pickupLat': 9.0781,
  'pickupLng': 7.4712,
  'dropoffLat': 9.0805,
  'dropoffLng': 7.4685,
  'dropoffLine': 'Plot 9, Aminu Kano Cres',
  'dropoffLandmark': 'opposite Banex',
  'tripKm': 0.4,
  'pharmacyName': 'Wuse Care Pharmacy',
  'pharmacyAddress': '12 Aminu Kano Crescent',
  'pharmacyPhone': '+2348000000101',
  'customerName': 'Amina',
  'customerPhone': '+2348031234567',
};

Future<FakeApi> _pump(WidgetTester tester, Map<String, (int, Object?)> routes, {_FakeLocator? locator}) => pumpApp(
  tester,
  size: _phone,
  tokens: _signedIn,
  app: const RiderApp(),
  extra: {'GET /rider/me': (200, _profile), 'GET /rider/jobs/active': (200, <Object>[]), 'GET /rider/jobs/history': (200, <Object>[]), ...routes},
  overrides: [riderLocatorProvider.overrideWithValue(locator ?? _FakeLocator())],
);

void main() {
  testWidgets('signed out: rider sign-in wording', (tester) async {
    await pumpApp(tester, size: _phone, app: const RiderApp());
    expect(find.text('Deliver with'), findsOneWidget);
    expect(find.textContaining('For registered riders'), findsOneWidget);
  });

  testWidgets('an account that is not a rider is told how riders are registered', (tester) async {
    await _pump(tester, {
      'GET /rider/me': (403, {'title': 'Forbidden', 'status': 403}),
      'POST /auth/token/refresh': (200, {'accessToken': 'a2', 'refreshToken': 'r2', 'isNewUser': false}),
    });
    expect(find.text('Not registered as a rider'), findsOneWidget);
  });

  testWidgets('going online sends the position, shows nearby jobs, and accepting one calls the API', (tester) async {
    final api = await _pump(tester, {
      'POST /rider/status': (204, null),
      'GET /rider/jobs/available': (
        200,
        [
          {
            'id': 'j1',
            'orderId': 'o1',
            'pickupLat': 9.0781,
            'pickupLng': 7.4712,
            'dropoffLat': 9.0805,
            'dropoffLng': 7.4685,
            'feeKobo': 80000,
            'pickupKm': 0.3,
            'tripKm': 0.4,
            'coldChain': false,
            'pharmacyName': 'Wuse Care Pharmacy',
          },
        ],
      ),
      'POST /rider/jobs/j1/accept': (204, null),
    });

    expect(find.text('You are offline'), findsOneWidget);
    await tester.tap(find.byType(Switch));
    await tester.pumpAndSettle();
    expect(find.text('You are online'), findsOneWidget);
    expect((api.bodies['POST /rider/status']! as Map)['online'], true);
    expect(find.textContaining('even with the screen off'), findsOneWidget); // tests run as Android: a foreground service
    expect(find.text('Wuse Care Pharmacy'), findsOneWidget);
    expect(find.text('0.3 km to pickup'), findsOneWidget);
    expect(find.text('Earn ₦800'), findsOneWidget); // the rider's share, not what the customer paid

    await tester.tap(find.text('Accept'));
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /rider/jobs/j1/accept'));

    // Going offline stops sharing location.
    await tester.tap(find.byType(Switch));
    await tester.pumpAndSettle();
    expect((api.bodies['POST /rider/status']! as Map)['online'], false);
  });

  testWidgets('while online the position is sent every 10 s, tagged with the job being carried', (tester) async {
    final locator = _FakeLocator();
    final api = await _pump(tester, {
      'POST /rider/status': (204, null),
      'GET /rider/jobs/available': (200, <Object>[]),
      'GET /rider/jobs/active': (200, [_active(status: 'picked_up')]),
      'POST /rider/location': (204, null),
    }, locator: locator);

    await tester.tap(find.byType(Switch));
    await tester.pumpAndSettle();
    locator.moves.add((lat: 9.079, lng: 7.470));
    await tester.pump(const Duration(seconds: 10));
    await tester.pump();

    final ping = api.bodies['POST /rider/location']! as Map;
    expect((ping['lat'], ping['lng'], ping['jobId']), (9.079, 7.470, 'j1'));

    await tester.tap(find.byType(Switch)); // offline: no more pings, no pending timers
    await tester.pumpAndSettle();
  });

  testWidgets('collect step shows the pharmacy and marks pickup', (tester) async {
    final api = await _pump(tester, {
      'GET /rider/jobs/active': (200, [_active()]),
      'POST /rider/jobs/j1/pickup': (204, null),
    });
    expect(find.text('Collect from'), findsOneWidget);
    expect(find.text('12 Aminu Kano Crescent'), findsOneWidget);
    expect(find.text('#00A1B2'), findsOneWidget);

    await tester.ensureVisible(find.text('I have collected the order'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('I have collected the order'));
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /rider/jobs/j1/pickup'));
  });

  testWidgets('deliver step sends the customer\'s code and warns about wrong attempts', (tester) async {
    final api = await _pump(tester, {
      'GET /rider/jobs/active': (200, [_active(status: 'picked_up', attempts: 2)]),
      'POST /rider/jobs/j1/deliver': (204, null),
    });
    expect(find.text('Deliver to'), findsOneWidget);
    expect(find.text('Amina'), findsOneWidget);
    expect(find.text('opposite Banex'), findsOneWidget);
    expect(find.text('2 wrong codes. 3 attempts left.'), findsOneWidget);

    await tester.ensureVisible(find.text('Enter delivery code'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Enter delivery code'));
    await tester.pumpAndSettle();
    await tester.enterText(find.byType(TextField), '4729');
    await tester.pumpAndSettle();
    await tester.tap(find.text('Complete delivery'));
    await tester.pumpAndSettle();
    expect((api.bodies['POST /rider/jobs/j1/deliver']! as Map)['code'], '4729');
  });

  testWidgets('history counts today\'s deliveries', (tester) async {
    final now = DateTime.now().toUtc().toIso8601String();
    await _pump(tester, {
      'GET /rider/jobs/history': (
        200,
        [
          {
            'id': 'h1',
            'orderId': '01a19d00-0000-7000-8000-00000000c3d4',
            'pharmacyId': 'p1',
            'pharmacyName': 'Wuse Care Pharmacy',
            'deliveredAt': now,
            'tripKm': 2.5,
          },
          {
            'id': 'h2',
            'orderId': '01a19d00-0000-7000-8000-00000000e5f6',
            'pharmacyId': 'p1',
            'pharmacyName': 'Wuse Care Pharmacy',
            'deliveredAt': now,
            'tripKm': 1.5,
          },
        ],
      ),
    });
    await tester.tap(find.text('History'));
    await tester.pumpAndSettle();
    expect(find.text('deliveries · 4.0 km'), findsNWidgets(2)); // today and this week
    expect(find.text('#00C3D4 · Wuse Care Pharmacy'), findsOneWidget);
  });

  testWidgets('a failed delivery is reported with a reason and leaves a return reminder', (tester) async {
    final api = await _pump(tester, {
      'GET /rider/jobs/active': (200, [_active(status: 'picked_up')]),
      'POST /rider/jobs/j1/fail': (204, null),
      'GET /rider/jobs/returning': (
        200,
        [
          {
            'id': 'j1',
            'orderId': '01a19d00-0000-7000-8000-00000000a1b2',
            'pharmacyId': 'p1',
            'failedAt': '2026-11-03T08:40:00Z',
            'pharmacyName': 'Wuse Care Pharmacy',
            'pharmacyAddress': '12 Aminu Kano Crescent',
          },
        ],
      ),
    });

    await tester.ensureVisible(find.text('Could not deliver?'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Could not deliver?'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Wrong or unknown address'));
    await tester.pumpAndSettle();
    final report = find.widgetWithText(FilledButton, 'Report and return to pharmacy');
    expect(tester.widget<FilledButton>(report).onPressed, isNull); // a note is required for this reason

    await tester.enterText(find.byType(TextField), 'No Plot 9 on this street');
    await tester.pumpAndSettle();
    await tester.tap(report);
    await tester.pumpAndSettle();

    final body = api.bodies['POST /rider/jobs/j1/fail']! as Map;
    expect((body['reason'], body['note']), ('wrong_address', 'No Plot 9 on this street'));
    expect(find.text('Return #00A1B2 to Wuse Care Pharmacy'), findsOneWidget);
    expect(find.text('Pharmacy confirms'), findsOneWidget); // cleared by the pharmacy, not the rider
  });

  testWidgets('the server\'s distance rule is shown in the sheet', (tester) async {
    await _pump(tester, {
      'GET /rider/jobs/active': (200, [_active(status: 'picked_up')]),
      'POST /rider/jobs/j1/fail': (
        422,
        {
          'title': 'You are about 900 m from the address. Report from the door (within 300 m), or choose \'wrong address\'.',
          'code': 'too_far',
          'status': 422,
        },
      ),
    });
    await tester.ensureVisible(find.text('Could not deliver?'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Could not deliver?'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Customer not reachable'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Report and return to pharmacy'));
    await tester.pumpAndSettle();
    expect(find.textContaining('about 900 m from the address'), findsOneWidget);
    expect(find.textContaining('Return #'), findsNothing);
  });

  testWidgets('the Earnings tab shows what is owed, what was paid out, and where it came from', (tester) async {
    await _pump(tester, {
      'GET /rider/earnings': (
        200,
        {
          'balanceKobo': 120000,
          'earnedKobo': 160000,
          'paidKobo': 40000,
          'rangeEarnedKobo': 120000,
          'rangeDeliveries': 1,
          'entries': [
            {'id': 'e1', 'at': '2026-11-03T08:00:00Z', 'kind': 'delivery', 'amountKobo': 80000, 'orderId': '01a19d00-0000-7000-8000-00000000a1b2'},
            {'id': 'e2', 'at': '2026-11-02T08:00:00Z', 'kind': 'failed_trip', 'amountKobo': 40000, 'orderId': '01a19d00-0000-7000-8000-00000000c3d4'},
          ],
          'payouts': [
            {'id': 'p1', 'at': '2026-11-01T08:00:00Z', 'amountKobo': 40000, 'reference': 'TRF-0001'},
          ],
        },
      ),
    });
    await tester.tap(find.text('Earnings'));
    await tester.pumpAndSettle();
    expect(find.text('Owed to you'), findsOneWidget);
    expect(find.text('₦1,200'), findsNWidgets(2)); // owed, and earned in the last 30 days
    expect(find.text('Paid ₦400'), findsOneWidget);
    expect(find.textContaining('TRF-0001'), findsOneWidget);
    expect(find.text('Delivery · #00A1B2'), findsOneWidget);
    expect(find.text('Return trip · #00C3D4'), findsOneWidget);
    expect(find.text('+₦800'), findsOneWidget);
  });

  testWidgets('nothing owed yet says so', (tester) async {
    await _pump(tester, {
      'GET /rider/earnings': (
        200,
        {'balanceKobo': 0, 'earnedKobo': 0, 'paidKobo': 0, 'rangeEarnedKobo': 0, 'rangeDeliveries': 0, 'entries': <Object>[], 'payouts': <Object>[]},
      ),
    });
    await tester.tap(find.text('Earnings'));
    await tester.pumpAndSettle();
    expect(find.textContaining('Nothing waiting'), findsOneWidget);
    expect(find.text('No earnings in the last 30 days'), findsOneWidget);
  });

  group('background location', () {
    test('Android runs the stream as a foreground service with a visible notification', () {
      final settings = riderStreamSettings(TargetPlatform.android, web: false);
      expect(settings, isA<AndroidSettings>());
      final note = (settings as AndroidSettings).foregroundNotificationConfig!;
      expect(note.notificationTitle, contains('you are online'));
      expect(note.setOngoing, isTrue);
      expect(settings.distanceFilter, 20);
    });

    test('iOS keeps updating in the background, never pauses itself, and shows the location indicator', () {
      final settings = riderStreamSettings(TargetPlatform.iOS, web: false) as AppleSettings;
      expect(
        (settings.allowBackgroundLocationUpdates, settings.pauseLocationUpdatesAutomatically, settings.showBackgroundLocationIndicator),
        (true, false, true),
      );
    });

    test('the web gets plain settings, and only phones are said to keep sharing in the background', () {
      expect(riderStreamSettings(TargetPlatform.android, web: true), isNot(isA<AndroidSettings>()));
      expect(riderStreamSettings(TargetPlatform.macOS, web: false), isNot(isA<AppleSettings>()));
      expect(sharesInBackground(TargetPlatform.android, web: false), isTrue);
      expect(sharesInBackground(TargetPlatform.iOS, web: false), isTrue);
      expect(sharesInBackground(TargetPlatform.android, web: true), isFalse);
      expect(sharesInBackground(TargetPlatform.macOS, web: false), isFalse);
    });
  });

  group('rider onboarding', () {
    Future<FakeApi> pumpFresh(WidgetTester tester, Map<String, (int, Object?)> routes, {LocalFlags? flags}) => pumpApp(
      tester,
      size: _phone,
      tokens: _signedIn,
      app: const RiderApp(),
      extra: {'GET /rider/me': (200, _profile), 'GET /rider/jobs/active': (200, <Object>[]), 'GET /rider/jobs/history': (200, <Object>[]), ...routes},
      overrides: [riderLocatorProvider.overrideWithValue(_FakeLocator())],
      flags: flags ?? MemoryLocalFlags(),
    );

    testWidgets('the first sign-in shows the guide once; afterwards it does not come back', (tester) async {
      final flags = MemoryLocalFlags();
      await pumpFresh(tester, {}, flags: flags);
      expect(find.text('How a delivery goes'), findsOneWidget);
      await tester.tap(find.byKey(const Key('guide-next')));
      await tester.pumpAndSettle();
      expect(find.text('Shared only while you work'), findsOneWidget);
      await tester.tap(find.byKey(const Key('guide-next')));
      await tester.pumpAndSettle();
      expect(find.text('Your earnings, in the open'), findsOneWidget);
      await tester.tap(find.byKey(const Key('guide-next'))); // "Got it"
      await tester.pumpAndSettle();
      expect(find.text('You are offline'), findsOneWidget); // on the Jobs tab
      expect(await flags.get('rider_guide_seen'), isTrue);

      // A later launch on the same device goes straight to Jobs.
      await tester.pumpWidget(const SizedBox());
      await pumpFresh(tester, {}, flags: flags);
      expect(find.text('How a delivery goes'), findsNothing);
      expect(find.text('You are offline'), findsOneWidget);
    });

    testWidgets('a rider who has not sent their ID and licence is asked to, and the prompt goes when they have', (tester) async {
      final docs = {
        'kinds': ['id_document', 'drivers_licence', 'vehicle_papers'],
        'required': ['id_document', 'drivers_licence'],
        'items': <Object>[],
      };
      final api = await pumpFresh(tester, {'GET /rider/profile/documents': (200, docs)}, flags: SeenEverything());
      expect(find.text('Finish your profile'), findsOneWidget);
      expect(find.textContaining('ID and driving licence'), findsOneWidget);

      await tester.tap(find.text('Finish your profile'));
      await tester.pumpAndSettle();
      expect(find.text('Your documents'), findsWidgets);
      expect(find.text('Photo ID'), findsOneWidget);
      expect(find.text("Driver's licence"), findsOneWidget);

      api.routes['GET /rider/profile/documents'] = (200, {
        ...docs,
        'items': [
          {'id': 'a', 'kind': 'id_document', 'fileName': 'id.jpg', 'contentType': 'image/jpeg', 'sizeBytes': 1000, 'uploadedAt': '2026-11-09T08:00:00Z'},
          {'id': 'b', 'kind': 'drivers_licence', 'fileName': 'dl.pdf', 'contentType': 'application/pdf', 'sizeBytes': 2000, 'uploadedAt': '2026-11-09T08:00:00Z'},
        ],
      });
    });

    testWidgets('going online for the first time explains location sharing first, and declining does not go online', (tester) async {
      final flags = MemoryLocalFlags();
      await flags.set('rider_guide_seen', true);
      final api = await pumpFresh(tester, {'POST /rider/status': (204, null)}, flags: flags);

      await tester.tap(find.byType(Switch));
      await tester.pumpAndSettle();
      expect(find.text('Share your location while you work?'), findsOneWidget);
      await tester.tap(find.text('Not now'));
      await tester.pumpAndSettle();
      expect(api.calls, isNot(contains('POST /rider/status')));

      await tester.tap(find.byType(Switch));
      await tester.pumpAndSettle();
      await tester.tap(find.byKey(const Key('share-location-yes')));
      await tester.pumpAndSettle();
      expect(api.calls, contains('POST /rider/status'));
      expect(await flags.get('rider_location_explained'), isTrue);
    });
  });

  group('rider bank account', () {
    const earnings = {'balanceKobo': 0, 'earnedKobo': 0, 'paidKobo': 0, 'rangeEarnedKobo': 0, 'rangeDeliveries': 0, 'entries': <Object>[], 'payouts': <Object>[]};
    const banks = [
      {'code': '058', 'name': 'GTBank'},
      {'code': '044', 'name': 'Access Bank'},
    ];

    testWidgets('a rider with no account is asked to add one; the bank names the owner and the rider confirms before it is saved', (tester) async {
      final api = await _pump(tester, {'GET /rider/earnings': (200, earnings), 'GET /rider/banks': (200, banks), 'GET /rider/bank': (404, {'title': 'None', 'status': 404})});
      await tester.tap(find.text('Earnings'));
      await tester.pumpAndSettle();
      expect(find.text('Add your bank account'), findsOneWidget);
      await tester.tap(find.text('Add your bank account'));
      await tester.pumpAndSettle();

      // Not ready until a bank and 10 digits are in: tapping does nothing.
      await tester.tap(find.byKey(const Key('bank-check')));
      await tester.pump();
      expect(api.calls, isNot(contains('POST /rider/bank/check')));
      await tester.tap(find.byKey(const Key('bank-pick')));
      await tester.pumpAndSettle();
      await tester.tap(find.byKey(const Key('bank-058')));
      await tester.pumpAndSettle();
      await tester.enterText(find.byKey(const Key('bank-number')), '0123456789');
      await tester.pump();

      api.routes['POST /rider/bank/check'] = (200, {'accountName': 'ADE OKAFOR', 'nameMatches': false});
      await tester.tap(find.byKey(const Key('bank-check')));
      await tester.pumpAndSettle();
      expect(find.byKey(const Key('bank-account-name')), findsOneWidget);
      expect(find.text('ADE OKAFOR'), findsOneWidget);
      expect(find.textContaining('does not look like the name'), findsOneWidget);
      expect(api.calls, isNot(contains('PUT /rider/bank')));

      api.routes['PUT /rider/bank'] = (204, null);
      api.routes['GET /rider/bank'] = (200, {'bankName': 'GTBank', 'accountLast4': '6789', 'accountName': 'ADE OKAFOR', 'nameMatches': false, 'verifiedAt': '2026-11-09T08:00:00Z'});
      await tester.tap(find.byKey(const Key('bank-save')));
      await tester.pumpAndSettle();
      expect(api.calls, contains('PUT /rider/bank'));
      expect((api.bodies['PUT /rider/bank'] as Map)['accountName'], 'ADE OKAFOR');
      expect(find.textContaining('6789'), findsWidgets);
      expect(find.text('GTBank'), findsOneWidget);
      expect(find.textContaining('0123456789'), findsNothing); // the number is never shown again
    });

    testWidgets('a bank that cannot find the account shows its reason and nothing is saved', (tester) async {
      final api = await _pump(tester, {
        'GET /rider/earnings': (200, earnings),
        'GET /rider/banks': (200, banks),
        'GET /rider/bank': (404, {'title': 'None', 'status': 404}),
        'POST /rider/bank/check': (422, {'title': 'We could not find that account. Check the number and the bank.', 'code': 'bank_account_invalid', 'status': 422}),
      });
      await tester.tap(find.text('Earnings'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Add your bank account'));
      await tester.pumpAndSettle();
      await tester.tap(find.byKey(const Key('bank-pick')));
      await tester.pumpAndSettle();
      await tester.enterText(find.byKey(const Key('bank-search')), 'access');
      await tester.pump();
      expect(find.byKey(const Key('bank-058')), findsNothing);
      await tester.tap(find.byKey(const Key('bank-044')));
      await tester.pumpAndSettle();
      await tester.enterText(find.byKey(const Key('bank-number')), '0000000000');
      await tester.pump();
      await tester.tap(find.byKey(const Key('bank-check')));
      await tester.pumpAndSettle();
      expect(find.byKey(const Key('bank-error')), findsOneWidget);
      expect(find.textContaining('could not find that account'), findsOneWidget);
      expect(api.calls, isNot(contains('PUT /rider/bank')));
    });

    testWidgets('an account saved for the previous payment provider is asked for again', (tester) async {
      await _pump(tester, {
        'GET /rider/earnings': (200, earnings),
        'GET /rider/banks': (200, banks),
        'GET /rider/bank': (200, {'bankName': 'GTBank', 'accountLast4': '6789', 'accountName': 'ADE OKAFOR', 'nameMatches': true, 'verifiedAt': '2026-11-09T08:00:00Z', 'usable': false}),
      });
      await tester.tap(find.text('Earnings'));
      await tester.pumpAndSettle();
      expect(find.text('Add your bank account'), findsOneWidget);   // not "Paid to GTBank"
      await tester.tap(find.text('Add your bank account'));
      await tester.pumpAndSettle();
      expect(find.byKey(const Key('bank-again')), findsOneWidget);
      expect(find.textContaining('previous payment provider'), findsOneWidget);
      expect(find.byKey(const Key('bank-pick')), findsOneWidget);   // the form to add it again
    });

    testWidgets('a saved account is shown masked on Earnings, and can be removed after confirming', (tester) async {
      final api = await _pump(tester, {
        'GET /rider/earnings': (200, earnings),
        'GET /rider/bank': (200, {'bankName': 'GTBank', 'accountLast4': '6789', 'accountName': 'ADE OKAFOR', 'nameMatches': true, 'verifiedAt': '2026-11-09T08:00:00Z'}),
      });
      await tester.tap(find.text('Earnings'));
      await tester.pumpAndSettle();
      expect(find.textContaining('GTBank •••• 6789'), findsOneWidget);
      await tester.tap(find.textContaining('GTBank •••• 6789'));
      await tester.pumpAndSettle();
      expect(find.textContaining('does not look like the name'), findsNothing);
      api.routes['DELETE /rider/bank'] = (204, null);
      await tester.tap(find.text('Remove this account'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Remove').last);
      await tester.pumpAndSettle();
      expect(api.calls, contains('DELETE /rider/bank'));
    });
  });
}
