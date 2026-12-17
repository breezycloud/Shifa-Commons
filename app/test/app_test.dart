import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/auth/token_store.dart';

import 'support/harness.dart';

void main() {
  testWidgets('signed out: sign-in screen rejects a non-Nigerian number before calling the API', (tester) async {
    final api = await pumpApp(tester, size: const Size(390, 844));
    expect(find.text('Send code'), findsOneWidget);

    await tester.enterText(find.byKey(const Key('phone')), '+1 415 555 0123');
    await tester.tap(find.text('Send code'));
    await tester.pumpAndSettle();

    expect(find.textContaining('Enter a Nigerian mobile number'), findsOneWidget);
    expect(api.calls.where((c) => c.contains('/auth/')), isEmpty);
  });

  testWidgets('sign-in sends the normalised number and moves to the code step', (tester) async {
    final api = await pumpApp(
      tester,
      size: const Size(390, 844),
      extra: {
        'POST /auth/otp/request': (202, {'challengeId': 'c1', 'expiresAt': '2026-11-02T12:00:00Z', 'resendAfterSeconds': 60}),
      },
    );
    await tester.enterText(find.byKey(const Key('phone')), '0803 123 4567');
    await tester.tap(find.text('Send code'));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 100));

    expect(api.calls, contains('POST /auth/otp/request'));
    expect(find.byKey(const Key('code')), findsOneWidget);
    expect(find.textContaining('+2348031234567'), findsOneWidget);
    await tester.pumpWidget(const SizedBox()); // stop the resend countdown timer
  });

  testWidgets('phone width: home in the prototype layout with the centre scan button', (tester) async {
    await pumpApp(tester, size: const Size(390, 844), tokens: const Tokens('a', 'r'));
    expect(find.textContaining('Medicines Fast', findRichText: true), findsOneWidget);
    expect(find.text('Wuse Care Pharmacy'), findsOneWidget);
    expect(find.text('AI Chat'), findsOneWidget);
    expect(find.byTooltip('Upload prescription'), findsOneWidget);
    expect(find.text('Upload prescription'), findsNothing); // the sidebar button is desktop-only
  });

  testWidgets('desktop width: sidebar navigation with the brand and upload button', (tester) async {
    await pumpApp(tester, size: const Size(1280, 800), tokens: const Tokens('a', 'r'));
    expect(find.text('Upload prescription'), findsOneWidget);
    expect(find.text('Shifa Commons'), findsOneWidget);
    expect(find.text('Pharmacies near you'), findsOneWidget);
  });

  testWidgets('an expired session that cannot refresh returns to sign-in', (tester) async {
    await pumpApp(
      tester,
      size: const Size(390, 844),
      tokens: const Tokens('expired', 'revoked'),
      extra: {
        'GET /me': (401, {'title': 'Unauthorized'}),
        'GET /orders': (401, {'title': 'Unauthorized'}),
        'POST /auth/token/refresh': (401, {'title': 'Unauthorized'}),
      },
    );
    await tester.pumpAndSettle();
    expect(find.text('Send code'), findsOneWidget);
  });

  for (final signedIn in [true, false]) {
    testWidgets('200% text size (accessibility) does not overflow ${signedIn ? 'home' : 'sign-in'}', (tester) async {
      tester.platformDispatcher.textScaleFactorTestValue = 2;
      addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
      await pumpApp(tester, size: const Size(390, 844), tokens: signedIn ? const Tokens('a', 'r') : null);
      if (signedIn) {
        await tester.scrollUntilVisible(find.text('Pharmacies near you'), 300, scrollable: find.byType(Scrollable).first);
        await tester.pumpAndSettle();
      }
      expect(find.text(signedIn ? 'Pharmacies near you' : 'Send code'), findsOneWidget);
      expect(tester.takeException(), isNull);
    });
  }

  testWidgets('a refill on hold explains why and fixes it in one tap', (tester) async {
    const plan = {
      'id': 'pl1',
      'pharmacyId': 'p1',
      'pharmacyName': 'Wuse Care Pharmacy',
      'prescriptionId': null,
      'items': [
        {'productId': 'x1', 'name': 'Amlodipine 5mg', 'qty': 1},
      ],
      'intervalDays': 30,
      'nextRunOn': '2026-11-20',
      'status': 'active',
      'holdReason': 'price_increase',
      'lastSubtotalKobo': 500000,
      'maxPriceIncreasePercent': 10,
      'paymentAuthorizationId': 'pm1',
      'deliveryLine': 'Plot 9, Aminu Kano Cres',
      'createdAt': '2026-11-02T11:06:44+00:00',
    };
    final api = await pumpApp(
      tester,
      size: const Size(390, 844),
      tokens: const Tokens('a', 'r'),
      extra: {
        'GET /refill-plans': (200, [plan]),
        'GET /payment-methods': (
          200,
          [
            {'id': 'pm1', 'kind': 'card', 'label': 'Visa •• 4081', 'createdAt': '2026-10-01T10:00:00Z'},
          ],
        ),
        'POST /refill-plans/pl1/resume': (204, null),
      },
    );

    // Home flags it.
    expect(find.text('A refill needs you'), findsOneWidget);

    await goTo(tester, '/refills');

    expect(find.text('Amlodipine 5mg × 1'), findsOneWidget);
    expect(find.text('Needs you'), findsOneWidget);
    expect(find.textContaining('more than your 10% limit'), findsOneWidget);
    expect(find.textContaining('Visa •• 4081'), findsOneWidget);
    expect(find.text('Last refill'), findsOneWidget);

    await tester.tap(find.text('Accept new price'));
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /refill-plans/pl1/resume'));
  });
}
