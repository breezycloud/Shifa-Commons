import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/main_partner.dart';

import 'support/harness.dart';

Map<String, Object?> _order(String status, {bool awaitingReturn = true, bool retryRequested = false, String? replyBy}) => {
  'awaitingReturn': awaitingReturn,
  'retryRequested': retryRequested,
  'replyBy': replyBy,
  'id': 'o1',
  'pharmacyId': 'p1',
  'pharmacyName': 'Wuse Care Pharmacy',
  'status': status,
  'fulfilment': 'delivery',
  'deliveryAddress': {'line1': 'Plot 9, Aminu Kano Cres', 'landmark': null, 'lat': 9.08, 'lng': 7.47},
  'prescriptionId': null,
  'subtotalKobo': 240000,
  'deliveryKobo': 80000,
  'serviceFeeKobo': 3600,
  'totalKobo': 323600,
  'handoverCode': '4729',
  'createdAt': '2026-11-03T08:00:00Z',
  'items': [
    {'productId': 'x1', 'productName': 'Ibuprofen 400mg', 'unitPriceKobo': 120000, 'qty': 2, 'rxRequired': false},
  ],
  'history': [
    {'fromStatus': 'ready', 'toStatus': 'out_for_delivery', 'note': null, 'at': '2026-11-03T08:20:00Z'},
    {
      'fromStatus': 'out_for_delivery',
      'toStatus': 'delivery_failed',
      'note': 'The rider could not reach you at the address.',
      'at': '2026-11-03T08:40:00Z',
    },
  ],
};

void main() {
  testWidgets('patient: explains the failure and sends it again to the same address', (tester) async {
    final api = await pumpApp(
      tester,
      size: const Size(430, 1400),
      tokens: const Tokens('a', 'r'),
      extra: {
        'GET /orders/o1': (200, _order('delivery_failed', replyBy: '2026-11-05T08:40:00Z')),
        'POST /orders/o1/retry-delivery': (200, {'waitingForReturn': true}),
      },
    );
    await goTo(tester, '/orders/o1');

    expect(find.text('We could not deliver this order'), findsOneWidget);
    expect(find.text('The rider could not reach you at the address.'), findsWidgets);
    expect(find.text('4'), findsNothing); // no delivery code while it is coming back
    expect(find.text('Choose by Thu 5 Nov, 9:40 AM. After that we cancel it and refund you in full.'), findsOneWidget);

    await tester.tap(find.text('Deliver again'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Send it again'));
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /orders/o1/retry-delivery'));
    expect((api.bodies['POST /orders/o1/retry-delivery']! as Map)['deliveryAddress'], isNull);
    expect(find.text('We will send it again as soon as it is back at Wuse Care Pharmacy.'), findsOneWidget);
  });

  testWidgets('patient: after asking to send it again, only cancelling is offered', (tester) async {
    await pumpApp(
      tester,
      size: const Size(430, 1400),
      tokens: const Tokens('a', 'r'),
      extra: {
        'GET /orders/o1': (
          200,
          {
            ..._order('delivery_failed', retryRequested: true),
            'history': [
              ...(_order('delivery_failed')['history']! as List),
              {
                'fromStatus': 'delivery_failed',
                'toStatus': 'delivery_failed',
                'note': 'You asked us to deliver again.',
                'at': '2026-11-03T08:45:00Z',
              },
            ],
          },
        ),
      },
    );
    await goTo(tester, '/orders/o1');
    expect(find.text('Update'), findsOneWidget);
    expect(find.text('The rider could not reach you at the address.'), findsWidgets); // the reason, not the later note
    expect(find.textContaining('You asked us to send it again'), findsOneWidget);
    expect(find.text('Deliver again'), findsNothing);
    expect(find.text('Cancel for a full refund'), findsOneWidget);
    expect(find.textContaining('Choose by'), findsNothing);
  });

  testWidgets('patient: cancelling says the refund is in full, delivery fee included', (tester) async {
    final api = await pumpApp(
      tester,
      size: const Size(430, 1400),
      tokens: const Tokens('a', 'r'),
      extra: {'GET /orders/o1': (200, _order('delivery_failed')), 'POST /orders/o1/cancel': (204, null)},
    );
    await goTo(tester, '/orders/o1');

    await tester.tap(find.text('Cancel for a full refund'));
    await tester.pumpAndSettle();
    expect(find.text('You get ₦3,236 back in full, delivery fee included.'), findsOneWidget);
    await tester.tap(find.text('Cancel order'));
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /orders/o1/cancel'));
  });

  testWidgets('pharmacy: a returning order shows in the Ready lane and is confirmed back', (tester) async {
    final api = await pumpApp(
      tester,
      size: const Size(1280, 900),
      tokens: const Tokens('a', 'r'),
      app: const PartnerApp(),
      extra: {
        'GET /partner/pharmacies/mine': (
          200,
          [
            {
              'id': 'p1',
              'name': 'Wuse Care Pharmacy',
              'area': 'Wuse II',
              'status': 'active',
              'isOpen24h': true,
              'isApplicant': true,
              'roles': ['pharmacy_owner'],
            },
          ],
        ),
        'GET /partner/pharmacies/p1/orders': (
          200,
          [
            {
              'id': '01a19d00-0000-7000-8000-00000000a1b2',
              'status': 'delivery_failed',
              'fulfilment': 'delivery',
              'subtotalKobo': 240000,
              'prescriptionId': null,
              'createdAt': '2026-11-03T08:00:00Z',
              'awaitingReturn': true,
              'retryRequested': true,
              'items': [
                {'productId': 'x1', 'productName': 'Ibuprofen 400mg', 'qty': 2, 'unitPriceKobo': 120000, 'rxRequired': false},
              ],
            },
          ],
        ),
        'POST /partner/orders/01a19d00-0000-7000-8000-00000000a1b2/returned': (204, null),
      },
    );
    expect(find.text('Ready'), findsWidgets);
    expect(find.text('Coming back'), findsOneWidget);
    expect(find.textContaining('The customer wants it sent again'), findsOneWidget);

    await tester.tap(find.text('Received back'));
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /partner/orders/01a19d00-0000-7000-8000-00000000a1b2/returned'));
  });
}
