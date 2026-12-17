import 'dart:convert';
import 'dart:typed_data';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/main_partner.dart';
import 'package:healthmarket/partner/partner_router.dart';

import 'support/harness.dart';

const _desk = Size(1280, 900);
const _signedIn = Tokens('a', 'r');

Map<String, Object?> _pharmacy({String status = 'active', List<String> roles = const ['pharmacy_owner'], bool applicant = true}) => {
  'id': 'p1',
  'name': 'Wuse Care Pharmacy',
  'area': 'Wuse II',
  'status': status,
  'isOpen24h': true,
  'isApplicant': applicant,
  'roles': roles,
};

Map<String, Object?> _order(String id, String status, {String fulfilment = 'pickup', bool rx = false}) => {
  'id': id,
  'status': status,
  'fulfilment': fulfilment,
  'subtotalKobo': 300000,
  'prescriptionId': rx ? 'rx1' : null,
  'createdAt': DateTime.now().toUtc().subtract(const Duration(minutes: 4)).toIso8601String(),
  'items': [
    {'productId': 'x1', 'productName': 'Paracetamol 500mg', 'qty': 2, 'unitPriceKobo': 150000, 'rxRequired': rx},
  ],
};

Future<FakeApi> _pump(WidgetTester tester, Map<String, (int, Object?)> routes, {Size size = _desk}) =>
    pumpApp(tester, size: size, tokens: _signedIn, app: const PartnerApp(), extra: routes);

void main() {
  testWidgets('signed out: partner sign-in has its own wording', (tester) async {
    await pumpApp(tester, size: _desk, app: const PartnerApp());
    expect(find.text('Your pharmacy,'), findsOneWidget);
    expect(find.textContaining('For licensed pharmacies'), findsOneWidget);
  });

  testWidgets('no pharmacy yet: invited to apply', (tester) async {
    await _pump(tester, {'GET /partner/pharmacies/mine': (200, <Object>[])});
    expect(find.text('Put your pharmacy in front of Abuja'), findsOneWidget);
    expect(find.text('Your CAC registration certificate'), findsOneWidget); // what to have ready
    expect(find.text('Apply to list a pharmacy'), findsOneWidget);
  });

  testWidgets('application under review shows its status and a way to check again', (tester) async {
    await _pump(tester, {
      'GET /partner/pharmacies/mine': (200, [_pharmacy(status: 'pending', roles: const [])]),
    });
    expect(find.text('Under review'), findsOneWidget);
    expect(find.text('Check my application again'), findsOneWidget);
  });

  testWidgets('one pharmacy opens straight into its order board; accepting calls the API', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/pharmacies/mine': (200, [_pharmacy()]),
      'GET /partner/pharmacies/p1/orders': (
        200,
        [
          _order('01a19d00-0000-7000-8000-00000000a1b2', 'placed'),
          _order('01a19d00-0000-7000-8000-00000000c3d4', 'preparing', fulfilment: 'delivery'),
        ],
      ),
      'POST /partner/orders/01a19d00-0000-7000-8000-00000000a1b2/accept': (204, null),
    });

    expect(find.text('New'), findsOneWidget);
    expect(find.text('In progress'), findsOneWidget);
    expect(find.text('#00A1B2'), findsOneWidget);
    expect(find.text('Earnings'), findsOneWidget); // owner sections

    await tester.tap(find.text('Accept'));
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /partner/orders/01a19d00-0000-7000-8000-00000000a1b2/accept'));
  });

  testWidgets('pickup hand-over sends the customer\'s code', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/pharmacies/mine': (200, [_pharmacy()]),
      'GET /partner/pharmacies/p1/orders': (200, [_order('01a19d00-0000-7000-8000-00000000e5f6', 'ready')]),
      'POST /partner/orders/01a19d00-0000-7000-8000-00000000e5f6/collected': (204, null),
    });

    await tester.tap(find.text('Hand over'));
    await tester.pumpAndSettle();
    await tester.enterText(find.byType(TextField), '4729');
    await tester.pumpAndSettle();
    await tester.tap(find.text('Confirm'));
    await tester.pumpAndSettle();

    const key = 'POST /partner/orders/01a19d00-0000-7000-8000-00000000e5f6/collected';
    expect(api.calls, contains(key));
    expect((api.bodies[key]! as Map)['pickupCode'], '4729');
  });

  testWidgets('an order placed for a child says who the medicine is for', (tester) async {
    await _pump(tester, {
      'GET /partner/pharmacies/mine': (200, [_pharmacy()]),
      'GET /partner/pharmacies/p1/orders': (
        200,
        [
          {..._order('01a19d00-0000-7000-8000-00000000a1b2', 'placed'), 'forLabel': 'Chidi Okonkwo, child, 8 yrs'},
        ],
      ),
    });
    expect(find.text('For Chidi Okonkwo, child, 8 yrs'), findsOneWidget);
  });

  testWidgets('staff see orders, prescriptions and stock but not earnings or team; they cannot approve', (tester) async {
    await _pump(tester, {
      'GET /partner/pharmacies/mine': (
        200,
        [
          _pharmacy(roles: const ['pharmacy_staff'], applicant: false),
        ],
      ),
      'GET /partner/pharmacies/p1/orders': (200, <Object>[]),
      'GET /partner/pharmacies/p1/prescriptions/queue': (200, <Object>[]),
      'GET /prescriptions/rx1/file': (200, Uint8List.fromList(utf8.encode('%PDF-1.4\n%%EOF'))),
    });
    expect(find.text('Earnings'), findsNothing);
    expect(find.text('Team'), findsNothing);

    await goTo(tester, '/p/p1/prescriptions/rx1', router: partnerRouterProvider);
    expect(find.text('A pharmacist must review this prescription'), findsOneWidget);
    expect(find.text('Approve'), findsNothing);
  });

  testWidgets('team: a person with two roles is one row, and removing someone removes every role they hold', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/pharmacies/mine': (200, [_pharmacy()]),
      'GET /partner/pharmacies/p1/orders': (200, <Object>[]),
      'GET /partner/pharmacies/p1/staff': (
        200,
        [
          {
            'userId': 'u-owner',
            'phoneE164': '+2348000000002',
            'fullName': 'Dev Pharmacist',
            'role': 'pharmacy_owner',
            'grantedAt': '2026-11-01T08:00:00Z',
          },
          {
            'userId': 'u-owner',
            'phoneE164': '+2348000000002',
            'fullName': 'Dev Pharmacist',
            'role': 'pharmacist',
            'grantedAt': '2026-11-01T08:00:00Z',
          },
          {'userId': 'u-two', 'phoneE164': '+2348031110055', 'fullName': 'Chika Eze', 'role': 'pharmacist', 'grantedAt': '2026-11-02T08:00:00Z'},
          {'userId': 'u-two', 'phoneE164': '+2348031110055', 'fullName': 'Chika Eze', 'role': 'pharmacy_staff', 'grantedAt': '2026-11-03T08:00:00Z'},
        ],
      ),
      'DELETE /partner/pharmacies/p1/staff/u-two/pharmacist': (204, null),
      'DELETE /partner/pharmacies/p1/staff/u-two/pharmacy_staff': (204, null),
    });
    await tester.tap(find.text('Team'));
    await tester.pumpAndSettle();

    expect(find.text('Dev Pharmacist'), findsOneWidget);
    expect(find.textContaining('Owner, Pharmacist'), findsOneWidget);
    expect(find.text('Chika Eze'), findsOneWidget);
    expect(find.byTooltip('Remove'), findsOneWidget); // the owner cannot be removed

    await tester.tap(find.byTooltip('Remove'));
    await tester.pumpAndSettle();
    await tester.tap(find.widgetWithText(TextButton, 'Remove'));
    await tester.pumpAndSettle();
    expect(
      api.calls,
      containsAll(['DELETE /partner/pharmacies/p1/staff/u-two/pharmacist', 'DELETE /partner/pharmacies/p1/staff/u-two/pharmacy_staff']),
    );
  });

  testWidgets('pharmacist approves a prescription with the details as written', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/pharmacies/mine': (
        200,
        [
          _pharmacy(roles: const ['pharmacist'], applicant: false),
        ],
      ),
      'GET /partner/pharmacies/p1/orders': (200, <Object>[]),
      'GET /partner/pharmacies/p1/prescriptions/queue': (200, <Object>[]),
      'GET /prescriptions/rx1/file': (200, Uint8List.fromList(utf8.encode('%PDF-1.4\n%%EOF'))),
      'POST /partner/prescriptions/rx1/start-review': (204, null),
      'POST /partner/prescriptions/rx1/approve': (204, null),
    });

    await goTo(tester, '/p/p1/prescriptions/rx1', router: partnerRouterProvider);
    expect(api.calls, contains('POST /partner/prescriptions/rx1/start-review')); // claimed for this pharmacist
    expect(find.text('PDF prescription'), findsOneWidget);

    await tester.tap(find.text('Approve'));
    await tester.pumpAndSettle();
    expect(find.text('Required'), findsNWidgets(2)); // prescriber and the first item
    expect(api.calls, isNot(contains('POST /partner/prescriptions/rx1/approve')));

    await tester.enterText(find.widgetWithText(TextFormField, 'Prescriber name'), 'Dr. Ngozi Eze');
    await tester.enterText(find.widgetWithText(TextFormField, 'Item 1'), 'Amlodipine 5mg tabs');
    await tester.enterText(find.widgetWithText(TextFormField, 'Qty'), '28');
    await tester.tap(find.text('Approve'));
    await tester.pumpAndSettle();

    final body = api.bodies['POST /partner/prescriptions/rx1/approve']! as Map;
    expect(body['prescriberName'], 'Dr. Ngozi Eze');
    expect(body['refillsAllowed'], 0);
    expect((body['items'] as List).single, {'writtenName': 'Amlodipine 5mg tabs', 'productId': null, 'dosage': null, 'quantity': 28});
  });

  testWidgets('phone width: bottom navigation and lanes as tabs', (tester) async {
    await _pump(tester, {
      'GET /partner/pharmacies/mine': (200, [_pharmacy()]),
      'GET /partner/pharmacies/p1/orders': (200, [_order('01a19d00-0000-7000-8000-00000000a1b2', 'placed')]),
    }, size: const Size(390, 844));
    expect(find.byKey(const Key('workspace-bar')), findsOneWidget);
    expect(find.byKey(const Key('workspace-sidebar')), findsNothing);
    expect(find.text('New · 1'), findsOneWidget);
    expect(find.text('Rx'), findsOneWidget); // 'Prescriptions' wrapped to two lines in the phone bar
    expect(find.text('Prescriptions'), findsNothing);
    expect(tester.takeException(), isNull);
  });

  group('payout account', () {
    const statement = {'creditsKobo': 0, 'debitsKobo': 0, 'netKobo': 0, 'lines': <Object>[]};
    const banks = [
      {'code': '058', 'name': 'GTBank'},
    ];

    testWidgets('the owner adds a payout account from Earnings; the bank names the owner and the number is never shown again', (tester) async {
      final api = await _pump(tester, {
        'GET /partner/pharmacies/mine': (200, [_pharmacy()]),
        'GET /partner/pharmacies/p1/payout-account': (404, {'title': 'None', 'status': 404}),
        'GET /partner/pharmacies/p1/payout-account/banks': (200, banks),
        'GET /partner/pharmacy/p1/earnings': (200, statement),
      });
      await tester.tap(find.text('Earnings').first);
      await tester.pumpAndSettle();
      expect(find.text('Add your payout account'), findsWidgets);
      await tester.tap(find.byKey(const Key('payout-card')));
      await tester.pumpAndSettle();
      expect(find.text('Where should we pay your sales?'), findsOneWidget);

      await tester.tap(find.byKey(const Key('bank-pick')));
      await tester.pumpAndSettle();
      await tester.tap(find.byKey(const Key('bank-058')));
      await tester.pumpAndSettle();
      await tester.enterText(find.byKey(const Key('bank-number')), '0123456789');
      await tester.pump();
      api.routes['POST /partner/pharmacies/p1/payout-account/check'] = (200, {'accountName': 'WUSE CARE PHARMACY', 'nameMatches': true});
      await tester.tap(find.byKey(const Key('bank-check')));
      await tester.pumpAndSettle();
      expect(find.text('WUSE CARE PHARMACY'), findsOneWidget);

      api.routes['PUT /partner/pharmacies/p1/payout-account'] = (200, {'bankName': 'GTBank', 'accountLast4': '6789', 'accountName': 'WUSE CARE PHARMACY', 'nameMatches': true, 'settling': true, 'verifiedAt': '2026-11-09T08:00:00Z'});
      api.routes['GET /partner/pharmacies/p1/payout-account'] = (200, {'bankName': 'GTBank', 'accountLast4': '6789', 'accountName': 'WUSE CARE PHARMACY', 'nameMatches': true, 'settling': true, 'verifiedAt': '2026-11-09T08:00:00Z'});
      await tester.tap(find.byKey(const Key('bank-save')));
      await tester.pumpAndSettle();
      expect((api.bodies['PUT /partner/pharmacies/p1/payout-account'] as Map)['accountName'], 'WUSE CARE PHARMACY');
      expect(find.textContaining('6789'), findsWidgets);
      expect(find.textContaining('0123456789'), findsNothing);
    });

    testWidgets('an account whose name differs is shown as held, not paid', (tester) async {
      await _pump(tester, {
        'GET /partner/pharmacies/mine': (200, [_pharmacy()]),
        'GET /partner/pharmacies/p1/payout-account': (200, {'bankName': 'GTBank', 'accountLast4': '6789', 'accountName': 'SOMEONE ELSE', 'nameMatches': false, 'settling': false, 'verifiedAt': '2026-11-09T08:00:00Z'}),
        'GET /partner/pharmacy/p1/earnings': (200, statement),
      });
      await tester.tap(find.text('Earnings').first);
      await tester.pumpAndSettle();
      expect(find.text('Waiting for a name check'), findsOneWidget);
      expect(find.textContaining('held until operations accepts it'), findsOneWidget);
    });
  });
}
