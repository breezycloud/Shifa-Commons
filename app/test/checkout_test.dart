import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:go_router/go_router.dart';
import 'package:healthmarket/core/auth/token_store.dart';

import 'support/harness.dart';

const _product = {
  'id': 'prod1',
  'genericName': 'Ibuprofen',
  'brandName': null,
  'strength': '400mg',
  'dosageForm': 'tablet',
  'packSize': '24X',
  'description': 'Anti-inflammatory pain relief.',
  'nafdacNo': null,
  'rxRequired': false,
  'imageUrl': null,
  'category': 'Pain & fever',
};
const _offer = {
  'pharmacyId': 'p1',
  'pharmacyName': 'Wuse Care Pharmacy',
  'area': 'Wuse II',
  'isOpen24h': true,
  'priceKobo': 120000,
  'stockQty': 20,
  'distanceKm': 0.2,
};

void main() {
  testWidgets('Buy Now opens checkout as a bottom sheet over the product page', (tester) async {
    await pumpApp(
      tester,
      size: const Size(390, 844),
      tokens: const Tokens('a', 'r'),
      extra: {
        'GET /products/prod1': (200, _product),
        'GET /products/prod1/offers': (200, [_offer]),
        'GET /products/popular': (200, <Object>[]),
      },
    );
    GoRouter.of(tester.element(find.byType(Scaffold).first)).go('/product/prod1');
    await tester.pump(const Duration(milliseconds: 500));
    await tester.pump(const Duration(milliseconds: 500));
    expect(find.text('Buy Now'), findsOneWidget);

    await tester.tap(find.text('Buy Now'));
    await tester.pump(const Duration(milliseconds: 600));
    await tester.pump(const Duration(milliseconds: 600));

    expect(find.text('Checkout'), findsOneWidget);
    expect(find.text('Place order and pay'), findsOneWidget);
    expect(find.text('Buy Now'), findsOneWidget, reason: 'the product page stays underneath the sheet');
    expect(tester.takeException(), isNull);
  });
}
