import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/misc.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/lab/lab_providers.dart';
import 'package:healthmarket/lab/lab_router.dart';
import 'package:healthmarket/main_lab.dart';

import 'support/harness.dart';

const _desk = Size(1280, 900);
const _phone = Size(390, 844);
const _signedIn = Tokens('a', 'r');

Map<String, Object?> _lab({String status = 'active', List<String> roles = const ['lab_staff'], bool owner = true}) => {
  'id': 'l1',
  'name': 'Sample Diagnostics Wuse',
  'status': status,
  'homeCollection': true,
  'isOwner': owner,
  'roles': roles,
};

Map<String, Object?> _booking(String status, {String id = 'b1', String mode = 'lab', String? collector}) => {
  'id': id,
  'patientId': 'p1',
  'patientName': 'Amina Bello',
  'patientPhone': '+2348031234567',
  'mode': mode,
  'windowStart': DateTime.now().toUtc().add(const Duration(hours: 1)).toIso8601String(),
  'windowEnd': DateTime.now().toUtc().add(const Duration(hours: 2)).toIso8601String(),
  'status': status,
  'address': mode == 'home' ? '{"line1":"Plot 9, Aminu Kano Cres","landmark":"opposite Banex"}' : null,
  'tests': 'Full blood count, Malaria test',
  'phlebotomistUserId': collector,
};

const _staff = [
  {'userId': 'u-owner', 'phoneE164': '+2348000000021', 'fullName': 'Lab Owner', 'role': 'lab_staff', 'grantedAt': '2026-11-01T08:00:00Z'},
  {'userId': 'u-nurse', 'phoneE164': '+2348031110099', 'fullName': 'Nurse Ada', 'role': 'lab_staff', 'grantedAt': '2026-11-02T08:00:00Z'},
];

const _tests = [
  {
    'id': 't1',
    'name': 'Full blood count',
    'sampleType': 'Blood',
    'fastingHours': 0,
    'turnaroundHours': 6,
    'priceKobo': 450000,
    'isPackage': false,
    'isActive': true,
  },
  {
    'id': 't2',
    'name': 'Executive package',
    'sampleType': 'Blood',
    'fastingHours': 10,
    'turnaroundHours': 48,
    'priceKobo': 3500000,
    'isPackage': true,
    'isActive': false,
  },
];

Future<FakeApi> _pump(WidgetTester tester, Map<String, (int, Object?)> routes, {Size size = _desk, List<Override> overrides = const []}) => pumpApp(
  tester,
  size: size,
  tokens: _signedIn,
  app: const LabApp(),
  extra: {
    'GET /partner/labs/mine': (200, [_lab()]),
    'GET /partner/labs/l1/staff': (200, _staff),
    ...routes,
  },
  overrides: overrides,
);

void main() {
  testWidgets('signed out: lab sign-in has its own wording', (tester) async {
    await pumpApp(tester, size: _desk, app: const LabApp());
    expect(find.text('Your lab,'), findsOneWidget);
    expect(find.textContaining('For licensed laboratories'), findsOneWidget);
  });

  testWidgets('no lab yet: invited to apply', (tester) async {
    await _pump(tester, {'GET /partner/labs/mine': (200, <Object>[])});
    expect(find.text('Take lab bookings from patients across Abuja'), findsOneWidget);
    expect(find.text('Your MLSCN laboratory licence'), findsOneWidget); // what to have ready
    expect(find.text('Apply to list a lab'), findsOneWidget);
  });

  testWidgets('application under review shows its status', (tester) async {
    await _pump(tester, {
      'GET /partner/labs/mine': (200, [_lab(status: 'pending', roles: const [])]),
    });
    expect(find.text('Under review'), findsOneWidget);
    expect(find.text('Check my application again'), findsOneWidget);
  });

  testWidgets('one approved lab opens into today\'s bookings; home bookings show where to go and who collects', (tester) async {
    await _pump(tester, {
      'GET /partner/labs/l1/bookings': (
        200,
        [_booking('confirmed', mode: 'home'), _booking('confirmed', id: 'b2', mode: 'home', collector: 'u-nurse')],
      ),
    });
    expect(find.text('Amina Bello · +2348031234567'), findsNWidgets(2));
    expect(find.text('Full blood count, Malaria test'), findsNWidgets(2));
    expect(find.text('Plot 9, Aminu Kano Cres, opposite Banex'), findsNWidgets(2));
    expect(find.text('Assign collector'), findsOneWidget); // only the one without a collector
    expect(find.text('Collector: Nurse Ada'), findsOneWidget);
    expect(find.text('Team'), findsOneWidget); // owner
  });

  testWidgets('a booking for a parent says whose sample it is', (tester) async {
    await _pump(tester, {
      'GET /partner/labs/l1/bookings': (
        200,
        [
          {..._booking('confirmed'), 'forLabel': 'Ngozi Okonkwo, parent, 67 yrs'},
        ],
      ),
    });
    expect(find.text('For Ngozi Okonkwo, parent, 67 yrs'), findsOneWidget);
    expect(find.text('Booked by Amina Bello · +2348031234567'), findsOneWidget);
  });

  testWidgets('assigning a collector sends their user id', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/labs/l1/bookings': (200, [_booking('confirmed', mode: 'home')]),
      'POST /partner/lab-bookings/b1/assign': (204, null),
    });
    await tester.tap(find.text('Assign collector'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Nurse Ada'));
    await tester.pumpAndSettle();
    expect((api.bodies['POST /partner/lab-bookings/b1/assign']! as Map)['userId'], 'u-nurse');
  });

  testWidgets('the workflow buttons follow the booking\'s state', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/labs/l1/bookings': (200, [_booking('confirmed')]),
      'POST /partner/lab-bookings/b1/collected': (204, null),
    });
    expect(find.text('Upload result'), findsNothing);
    await tester.tap(find.text('Sample collected'));
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /partner/lab-bookings/b1/collected'));
  });

  testWidgets('uploading a result sends the chosen file', (tester) async {
    final api = await _pump(
      tester,
      {
        'GET /partner/labs/l1/bookings': (200, [_booking('processing')]),
        'POST /partner/lab-bookings/b1/results': (201, {'id': 'r1'}),
      },
      overrides: [
        resultPickerProvider.overrideWithValue(() async => PickedResult('fbc-result.pdf', Uint8List.fromList([0x25, 0x50, 0x44, 0x46]))),
      ],
    );
    await tester.tap(find.text('Upload result'));
    await tester.pumpAndSettle();
    final form = api.bodies['POST /partner/lab-bookings/b1/results']! as FormData;
    expect(form.files.single.key, 'file');
    expect(form.files.single.value.filename, 'fbc-result.pdf');
  });

  testWidgets('catalogue: shows prices and what is off; the switch updates the test; adding validates the price', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/labs/l1/bookings': (200, <Object>[]),
      'GET /partner/labs/l1/tests': (200, _tests),
      'PUT /partner/labs/l1/tests/t2': (204, null),
      'POST /partner/labs/l1/tests': (201, {'id': 't3'}),
    });
    await goTo(tester, '/l/l1/tests', router: labRouterProvider);
    expect(find.textContaining('₦4,500'), findsOneWidget);
    expect(find.text('Package'), findsOneWidget);

    await tester.tap(find.byType(Switch).last); // switch the package on
    await tester.pumpAndSettle();
    expect((api.bodies['PUT /partner/labs/l1/tests/t2']! as Map)['isActive'], true);

    await tester.pump(const Duration(seconds: 5)); // let the "Saved" snackbar leave the button alone
    await tester.pumpAndSettle();
    await tester.tap(find.text('Add test'));
    await tester.pumpAndSettle();
    await tester.enterText(find.widgetWithText(TextFormField, 'Test name'), 'Lipid profile');
    await tester.tap(find.text('Save'));
    await tester.pumpAndSettle();
    expect(find.text('Enter a price above zero'), findsOneWidget);
    expect(api.calls, isNot(contains('POST /partner/labs/l1/tests')));

    await tester.enterText(find.widgetWithText(TextFormField, 'Price (₦)'), '12,500');
    await tester.tap(find.text('Save'));
    await tester.pumpAndSettle();
    final body = api.bodies['POST /partner/labs/l1/tests']! as Map;
    expect((body['name'], body['priceKobo'], body['turnaroundHours'], body['isActive']), ('Lipid profile', 1250000, 24, true));
  });

  testWidgets('the owner adds a person by phone; staff do not see the team page', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/labs/l1/bookings': (200, <Object>[]),
      'POST /partner/labs/l1/staff': (201, {'userId': 'u3'}),
    });
    await goTo(tester, '/l/l1/team', router: labRouterProvider);
    expect(find.text('Nurse Ada'), findsOneWidget);
    await tester.tap(find.text('Add person'));
    await tester.pumpAndSettle();
    await tester.enterText(find.byType(TextField), '0803 111 0044');
    await tester.pumpAndSettle();
    await tester.tap(find.widgetWithText(FilledButton, 'Add'));
    await tester.pumpAndSettle();
    expect((api.bodies['POST /partner/labs/l1/staff']! as Map)['phone'], '+2348031110044');
  });

  testWidgets('the owner removes a team member', (tester) async {
    final api = await _pump(tester, {'GET /partner/labs/l1/bookings': (200, <Object>[]), 'DELETE /partner/labs/l1/staff/u-nurse': (204, null)});
    await goTo(tester, '/l/l1/team', router: labRouterProvider);
    await tester.tap(find.descendant(of: find.widgetWithText(ListTile, 'Nurse Ada'), matching: find.byTooltip('Remove')));
    await tester.pumpAndSettle();
    expect(find.text('They lose access within 15 minutes, when their current session expires.'), findsOneWidget);
    await tester.tap(find.widgetWithText(TextButton, 'Remove'));
    await tester.pumpAndSettle();
    expect(api.calls, contains('DELETE /partner/labs/l1/staff/u-nurse'));
  });

  testWidgets('the owner sees earnings for the lab; staff do not', (tester) async {
    await _pump(tester, {
      'GET /partner/labs/l1/bookings': (200, <Object>[]),
      'GET /partner/lab/l1/earnings': (
        200,
        {
          'creditsKobo': 760000,
          'debitsKobo': 0,
          'netKobo': 760000,
          'lines': [
            {'at': '2026-11-03T10:00:00Z', 'direction': 'C', 'amountKobo': 760000, 'memo': ''},
          ],
        },
      ),
    });
    await tester.tap(find.text('Earnings'));
    await tester.pumpAndSettle();
    expect(find.text('Bookings after commission'), findsOneWidget);
    expect(find.textContaining('₦7,600'), findsWidgets);
    expect(find.text('Lab booking'), findsOneWidget);
  });

  testWidgets('staff see bookings and tests but not the team', (tester) async {
    await _pump(tester, {
      'GET /partner/labs/mine': (200, [_lab(owner: false)]),
      'GET /partner/labs/l1/bookings': (200, <Object>[]),
    });
    expect(find.text('Bookings'), findsWidgets); // the sidebar item and the page title
    expect(find.text('Tests'), findsOneWidget);
    expect(find.text('Team'), findsNothing);
    expect(find.text('Earnings'), findsNothing); // the owner's
  });

  testWidgets('phone width: bottom navigation', (tester) async {
    await _pump(tester, {
      'GET /partner/labs/l1/bookings': (200, [_booking('confirmed')]),
    }, size: _phone);
    expect(find.byKey(const Key('workspace-bar')), findsOneWidget);
    expect(find.byKey(const Key('workspace-sidebar')), findsNothing);
    expect(find.text('Amina Bello · +2348031234567'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });
}
