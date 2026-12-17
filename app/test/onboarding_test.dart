import 'dart:typed_data';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/core/local_flags.dart';
import 'package:healthmarket/core/onboarding/application_screen.dart';
import 'package:healthmarket/core/onboarding/documents.dart';
import 'package:healthmarket/main_partner.dart';

import 'support/harness.dart';

const _phone = Size(390, 844);
const _desk = Size(1280, 900);
const _signedIn = Tokens('a', 'r');

Map<String, Object?> _me({required bool onboarded}) => {
  'id': 'u1',
  'phone': '+2348031234567',
  'email': null,
  'fullName': null,
  'dateOfBirth': null,
  'sex': null,
  'roles': ['customer'],
  'onboarded': onboarded,
};

Map<String, Object?> _doc(String kind, {String id = 'd1'}) =>
    {'id': id, 'kind': kind, 'fileName': '$kind.pdf', 'contentType': 'application/pdf', 'sizeBytes': 20480, 'uploadedAt': '2026-11-09T08:00:00Z'};

Map<String, Object?> _docs(List<Map<String, Object?>> items) => {
  'kinds': ['cac_certificate', 'pcn_premises_licence', 'superintendent_licence'],
  'required': ['cac_certificate', 'pcn_premises_licence'],
  'items': items,
};

Map<String, Object?> _pharmacy({String status = 'pending', List<String> roles = const []}) =>
    {'id': 'p1', 'name': 'Wuse Care Pharmacy', 'area': 'Wuse II', 'status': status, 'isOpen24h': true, 'isApplicant': true, 'roles': roles};

class _AlreadyApplied extends JustApplied {
  _AlreadyApplied(this._id);
  final String _id;

  @override
  String? build() => _id;
}

void main() {
  group('patient welcome', () {
    testWidgets('a new account is taken through the welcome once, and what they chose is saved', (tester) async {
      final api = await pumpApp(
        tester,
        size: _phone,
        tokens: _signedIn,
        extra: {
          'GET /me': (200, _me(onboarded: false)),
          'PUT /me': (204, null),
          'POST /me/consents': (204, null),
          'POST /me/onboarding/complete': (204, null),
        },
      );
      expect(find.text('Care that comes to you'), findsOneWidget); // not Home
      expect(find.textContaining('Find Your', findRichText: true), findsNothing);

      // Once they finish, the profile says so.
      api.onCall = (key) {
        if (key == 'POST /me/onboarding/complete') api.routes['GET /me'] = (200, _me(onboarded: true));
      };
      await tester.enterText(find.byKey(const Key('welcome-name')), 'Amina Bello');
      await tester.tap(find.byKey(const Key('welcome-next')));
      await tester.pumpAndSettle();
      expect(find.text('Where should we deliver?'), findsOneWidget);
      await tester.tap(find.byKey(const Key('welcome-next')));
      await tester.pumpAndSettle();
      expect(find.text('You choose what we use'), findsOneWidget);
      await tester.tap(find.byKey(const Key('welcome-assistant'))); // opts in to the assistant, leaves marketing off
      await tester.pumpAndSettle();
      await tester.tap(find.byKey(const Key('welcome-next')));
      await tester.pumpAndSettle();
      expect(find.text('Stay in the loop'), findsOneWidget);
      await tester.tap(find.byKey(const Key('welcome-next')));
      await tester.pumpAndSettle();

      expect((api.bodies['PUT /me']! as Map)['fullName'], 'Amina Bello');
      expect(api.calls.where((c) => c == 'POST /me/consents'), hasLength(1)); // only the one they switched on
      expect((api.bodies['POST /me/consents']! as Map)['purpose'], 'ai_profile_context');
      expect(api.calls, contains('POST /me/onboarding/complete'));
      expect(find.textContaining('Find Your', findRichText: true), findsOneWidget); // on Home
      expect(find.text('Care that comes to you'), findsNothing);
    });

    testWidgets('skipping goes straight to Home without changing anything else', (tester) async {
      final api = await pumpApp(
        tester,
        size: _phone,
        tokens: _signedIn,
        extra: {'GET /me': (200, _me(onboarded: false)), 'POST /me/onboarding/complete': (204, null)},
      );
      api.onCall = (key) {
        if (key == 'POST /me/onboarding/complete') api.routes['GET /me'] = (200, _me(onboarded: true));
      };
      await tester.tap(find.byKey(const Key('welcome-skip')));
      await tester.pumpAndSettle();
      expect(api.calls, contains('POST /me/onboarding/complete'));
      expect(api.calls, isNot(contains('PUT /me')));
      expect(api.calls, isNot(contains('POST /me/consents')));
      expect(find.textContaining('Find Your', findRichText: true), findsOneWidget);
    });

    testWidgets('someone who has been through it never sees it again', (tester) async {
      await pumpApp(tester, size: _phone, tokens: _signedIn, extra: {'GET /me': (200, _me(onboarded: true))});
      expect(find.text('Care that comes to you'), findsNothing);
      expect(find.textContaining('Find Your', findRichText: true), findsOneWidget);
    });
  });

  group('pharmacy application', () {
    Future<FakeApi> pump(WidgetTester tester, Map<String, (int, Object?)> routes, {Size size = _desk}) =>
        pumpApp(tester, size: size, tokens: _signedIn, app: const PartnerApp(), extra: routes, overrides: [
          documentPickerProvider.overrideWithValue(() async => PickedDocument('pcn.pdf', Uint8List.fromList('%PDF-1.4'.codeUnits))),
        ]);

    testWidgets('the application shows what is still needed, and sending a document updates it', (tester) async {
      final api = await pump(tester, {
        'GET /partner/pharmacies/mine': (200, [_pharmacy()]),
        'GET /partner/pharmacies/p1/documents': (200, _docs([])),
        'POST /partner/pharmacies/p1/documents': (201, _doc('pcn_premises_licence')),
      });
      expect(find.text('Under review'), findsOneWidget);
      expect(find.text('Documents 0 of 2'), findsOneWidget);

      await tester.tap(find.text('Wuse Care Pharmacy'));
      await tester.pumpAndSettle();
      expect(find.text('Send your documents'), findsOneWidget);
      expect(find.text('Needed'), findsNWidgets(2));
      expect(find.text('CAC certificate'), findsOneWidget);
      expect(find.text('PCN premises licence'), findsOneWidget);

      // Sending one: the list now has it, and the screen follows.
      api.onCall = (key) {
        if (key == 'POST /partner/pharmacies/p1/documents') api.routes['GET /partner/pharmacies/p1/documents'] = (200, _docs([_doc('pcn_premises_licence')]));
      };
      await tester.tap(find.text('Send PCN premises licence'));
      await tester.pumpAndSettle();
      expect(api.calls, contains('POST /partner/pharmacies/p1/documents'));
      expect(find.text('Needed'), findsOneWidget);
      expect(find.textContaining('pcn_premises_licence.pdf'), findsOneWidget);

      // With both required documents in, the reviewer's turn is what it says.
      api.onCall = null;
      api.routes['GET /partner/pharmacies/p1/documents'] = (200, _docs([_doc('pcn_premises_licence'), _doc('cac_certificate', id: 'd2')]));
      await tester.tap(find.text('Send a replacement').first);
      await tester.pumpAndSettle();
      expect(find.text('With our reviewers'), findsOneWidget);
    });

    testWidgets('a sent-back application shows the reviewer\'s reason, lets the owner fix details and resubmit', (tester) async {
      final api = await pump(tester, {
        'GET /partner/pharmacies/mine': (200, [_pharmacy(status: 'needs_changes')]),
        'GET /partner/pharmacies/p1/documents': (
          200,
          {
            ..._docs([_doc('cac_certificate', id: 'd2'), _doc('pcn_premises_licence')]),
            'review': {'decision': 'needs_changes', 'reason': 'The PCN licence photo is blurred.', 'documentKinds': ['pcn_premises_licence'], 'at': '2026-11-09T09:00:00Z'},
          },
        ),
        'POST /partner/pharmacies/p1/documents/resubmit': (204, null),
        'POST /partner/pharmacies/p1/resubmit': (204, null),
      });
      expect(find.text('Needs changes'), findsOneWidget);
      await tester.tap(find.text('Wuse Care Pharmacy'));
      await tester.pumpAndSettle();
      expect(find.textContaining('PCN licence photo is blurred'), findsOneWidget);
      expect(find.text('Reviewer asked for this'), findsOneWidget);
      expect(find.byKey(const Key('application-edit')), findsOneWidget);
      await tester.scrollUntilVisible(find.byKey(const Key('application-resubmit')), 300);
      await tester.pumpAndSettle();

      await tester.tap(find.byKey(const Key('application-resubmit')));
      await tester.pumpAndSettle();
      expect(api.calls.where((c) => c.endsWith('/resubmit')), isNotEmpty);
    });

    testWidgets('a turned-down application says so with the reason and offers no way to resubmit', (tester) async {
      await pump(tester, {
        'GET /partner/pharmacies/mine': (200, [_pharmacy(status: 'rejected')]),
        'GET /partner/pharmacies/p1/documents': (
          200,
          {
            ..._docs([_doc('cac_certificate', id: 'd2'), _doc('pcn_premises_licence')]),
            'review': {'decision': 'rejected', 'reason': 'The licence is not on the PCN register.', 'documentKinds': <String>[], 'at': '2026-11-09T09:00:00Z'},
          },
        ),
      });
      expect(find.text('Not approved'), findsOneWidget);
      await tester.tap(find.text('Wuse Care Pharmacy'));
      await tester.pumpAndSettle();
      expect(find.textContaining('not on the PCN register'), findsOneWidget);
      expect(find.byKey(const Key('application-resubmit')), findsNothing);
      expect(find.byKey(const Key('application-edit')), findsNothing);
    });

    testWidgets('an application just sent opens by itself on the landing page', (tester) async {
      await pumpApp(
        tester,
        size: _desk,
        tokens: _signedIn,
        app: const PartnerApp(),
        extra: {
          'GET /partner/pharmacies/mine': (200, [_pharmacy()]),
          'GET /partner/pharmacies/p1/documents': (200, _docs([])),
        },
        overrides: [justAppliedProvider.overrideWith(() => _AlreadyApplied('p1'))],
      );
      expect(find.text('Your application'), findsOneWidget);
      expect(find.text('Send your documents'), findsOneWidget);
    });

    testWidgets('a new pharmacy owner gets a "Get your pharmacy ready" list until stock and team are in', (tester) async {
      await pump(tester, {
        'GET /partner/pharmacies/mine': (200, [_pharmacy(status: 'active', roles: const ['pharmacy_owner'])]),
        'GET /partner/pharmacies/p1/orders': (200, <Object>[]),
        'GET /partner/pharmacies/p1/listings': (200, <Object>[]),
        'GET /partner/pharmacies/p1/staff': (200, [
          {'userId': 'u1', 'fullName': 'Owner', 'phoneE164': '+2348031234567', 'role': 'pharmacy_owner', 'grantedAt': '2026-11-09T08:00:00Z'},
          {'userId': 'u1', 'fullName': 'Owner', 'phoneE164': '+2348031234567', 'role': 'pharmacist', 'grantedAt': '2026-11-09T08:00:00Z'}, // one person, two roles
        ]),
      });
      expect(find.text('Get your pharmacy ready'), findsOneWidget);
      expect(find.text('Add your stock'), findsOneWidget);
      expect(find.text('Add your team'), findsOneWidget);
      expect(find.text('Add your payout account'), findsOneWidget);
      expect(find.text('0 of 3'), findsOneWidget);
    });

    testWidgets('the list is gone once there is stock and a team', (tester) async {
      await pump(tester, {
        'GET /partner/pharmacies/mine': (200, [_pharmacy(status: 'active', roles: const ['pharmacy_owner'])]),
        'GET /partner/pharmacies/p1/orders': (200, <Object>[]),
        'GET /partner/pharmacies/p1/payout-account': (200, {'bankName': 'GTBank', 'accountLast4': '6789', 'accountName': 'WUSE CARE PHARMACY', 'nameMatches': true, 'settling': true, 'verifiedAt': '2026-11-09T08:00:00Z'}),
        'GET /partner/pharmacies/p1/listings': (200, [
          {'productId': 'x1', 'productName': 'Paracetamol 500mg', 'priceKobo': 150000, 'stockQty': 20, 'expiresOn': null, 'updatedAt': '2026-11-09T08:00:00Z'},
        ]),
        'GET /partner/pharmacies/p1/staff': (200, [
          {'userId': 'u1', 'fullName': 'Owner', 'phoneE164': '+2348031234567', 'role': 'pharmacy_owner', 'grantedAt': '2026-11-09T08:00:00Z'},
          {'userId': 'u1', 'fullName': 'Owner', 'phoneE164': '+2348031234567', 'role': 'pharmacist', 'grantedAt': '2026-11-09T08:00:00Z'}, // one person, two roles
          {'userId': 'u2', 'fullName': 'Chidi', 'phoneE164': '+2348031234568', 'role': 'pharmacy_staff', 'grantedAt': '2026-11-09T08:00:00Z'},
        ]),
      });
      expect(find.text('Get your pharmacy ready'), findsNothing);
    });
  });

  test('the local flags remember a yes', () async {
    final flags = MemoryLocalFlags();
    expect(await flags.get('x'), isFalse);
    await flags.set('x', true);
    expect(await flags.get('x'), isTrue);
  });
}
