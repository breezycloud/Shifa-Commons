import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:go_router/go_router.dart';
import 'package:healthmarket/core/auth/auth_controller.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/core/push/push.dart';
import 'package:healthmarket/core/widgets/workspace.dart';
import 'package:healthmarket/main_partner.dart';
import 'package:healthmarket/main_rider.dart';
import 'package:healthmarket/partner/partner_router.dart';
import 'package:healthmarket/rider/rider_router.dart';
import 'package:healthmarket/router.dart';

import 'support/harness.dart';

const _phone = Size(390, 844);
const _orderId = '01a19d00-0000-7000-8000-00000000a1b2';

class FakePush implements PushTransport {
  FakePush({this.initial, this.allowed = true});
  final PushMessage? initial;
  final bool allowed;
  final _refresh = StreamController<String>.broadcast();
  final _foreground = StreamController<PushMessage>.broadcast();
  final _opened = StreamController<PushMessage>.broadcast();
  int permissionAsks = 0;

  @override
  String get platform => 'android';
  @override
  Future<bool> requestPermission() async {
    permissionAsks++;
    return allowed;
  }

  @override
  Future<String?> token() async => 'device-token-0000000001';
  @override
  Stream<String> get tokenRefresh => _refresh.stream;
  @override
  Stream<PushMessage> get foreground => _foreground.stream;
  @override
  Stream<PushMessage> get opened => _opened.stream;
  @override
  Future<PushMessage?> initialMessage() async => initial;

  void refresh(String token) => _refresh.add(token);
  void arrive(PushMessage m) => _foreground.add(m);
  void tap(PushMessage m) => _opened.add(m);
}

String _location(WidgetTester tester, Provider<GoRouter> router) =>
    ProviderScope.containerOf(tester.element(find.byType(MaterialApp))).read(router).routerDelegate.currentConfiguration.uri.toString();

const _orderUpdate = PushMessage(title: 'Order update', body: 'Order #00A1B2: Your order is ready.', data: {'type': 'order', 'id': _orderId});

void main() {
  testWidgets('signed in: the device is registered, and a tapped notification opens its order', (tester) async {
    final push = FakePush();
    final api = await pumpApp(tester, size: _phone, tokens: const Tokens('a', 'r'), overrides: [pushTransportProvider.overrideWithValue(push)]);

    expect(api.calls, contains('POST /me/devices'));
    expect(api.bodies['POST /me/devices'], {'token': 'device-token-0000000001', 'platform': 'android'});

    push.tap(_orderUpdate);
    await tester.pumpAndSettle();
    expect(_location(tester, routerProvider), '/orders/$_orderId');

    api.calls.clear();
    push.refresh('device-token-0000000002');
    await tester.pumpAndSettle();
    expect(api.bodies['POST /me/devices'], {'token': 'device-token-0000000002', 'platform': 'android'});
  });

  testWidgets('a notification that launched the app opens once the session is restored', (tester) async {
    await pumpApp(
      tester,
      size: _phone,
      tokens: const Tokens('a', 'r'),
      overrides: [pushTransportProvider.overrideWithValue(FakePush(initial: _orderUpdate))],
    );
    expect(_location(tester, routerProvider), '/orders/$_orderId');
  });

  testWidgets('signed out: nothing is registered and a tap waits for sign-in', (tester) async {
    final push = FakePush(initial: _orderUpdate);
    final api = await pumpApp(tester, size: _phone, overrides: [pushTransportProvider.overrideWithValue(push)]);
    expect(api.calls, isNot(contains('POST /me/devices')));
    expect(push.permissionAsks, 0);
    expect(_location(tester, routerProvider), '/sign-in');
  });

  testWidgets('declining notifications registers nothing', (tester) async {
    final api = await pumpApp(
      tester,
      size: _phone,
      tokens: const Tokens('a', 'r'),
      overrides: [pushTransportProvider.overrideWithValue(FakePush(allowed: false))],
    );
    expect(api.calls, isNot(contains('POST /me/devices')));
  });

  testWidgets('a message that arrives while the app is open is shown, with a way to open it', (tester) async {
    final push = FakePush();
    await pumpApp(tester, size: _phone, tokens: const Tokens('a', 'r'), overrides: [pushTransportProvider.overrideWithValue(push)]);

    push.arrive(_orderUpdate);
    await tester.pumpAndSettle();
    expect(find.text('Order update: Order #00A1B2: Your order is ready.'), findsOneWidget);

    await tester.tap(find.text('Open'));
    await tester.pumpAndSettle();
    expect(_location(tester, routerProvider), '/orders/$_orderId');
  });

  testWidgets('sign-out removes the device while the session still works', (tester) async {
    final api = await pumpApp(
      tester,
      size: _phone,
      tokens: const Tokens('a', 'r'),
      extra: {'POST /me/devices': (204, null), 'DELETE /me/devices/device-token-0000000001': (204, null), 'POST /auth/logout': (204, null)},
      overrides: [pushTransportProvider.overrideWithValue(FakePush())],
    );
    unawaited(ProviderScope.containerOf(tester.element(find.byType(MaterialApp))).read(authProvider.notifier).signOut());
    await tester.pumpAndSettle();

    final delete = api.calls.indexOf('DELETE /me/devices/device-token-0000000001');
    expect(delete, greaterThanOrEqualTo(0));
    expect(delete, lessThan(api.calls.indexOf('POST /auth/logout')));
  });

  testWidgets('partner app: a new-order notification opens that pharmacy\'s board', (tester) async {
    final push = FakePush();
    await pumpApp(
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
        'GET /partner/pharmacies/0190a001-0000-7000-8000-000000000001/orders': (200, <Object>[]),
      },
      overrides: [pushTransportProvider.overrideWithValue(push)],
    );

    push.tap(
      const PushMessage(title: 'New order', data: {'type': 'partner_order', 'id': _orderId, 'pharmacyId': '0190a001-0000-7000-8000-000000000001'}),
    );
    await tester.pumpAndSettle();
    expect(_location(tester, partnerRouterProvider), '/p/0190a001-0000-7000-8000-000000000001/orders');
  });

  testWidgets('rider app: a job alert shows the Jobs tab, wherever the rider was', (tester) async {
    final push = FakePush();
    await pumpApp(
      tester,
      size: _phone,
      tokens: const Tokens('a', 'r'),
      app: const RiderApp(),
      extra: {
        'POST /me/devices': (204, null),
        'GET /rider/me': (
          200,
          {'vehicle': 'Motorcycle', 'plate': null, 'coldChain': false, 'status': 'active', 'isOnline': false, 'lastSeenAt': null},
        ),
        'GET /rider/jobs/active': (200, <Object>[]),
        'GET /rider/jobs/returning': (200, <Object>[]),
        'GET /rider/jobs/history': (200, <Object>[]),
      },
      overrides: [pushTransportProvider.overrideWithValue(push)],
    );
    int bar() => tester.widget<WorkspaceFrame>(find.byType(WorkspaceFrame)).index;

    await tester.tap(find.text('History'));
    await tester.pumpAndSettle();
    expect(bar(), 1);

    push.tap(const PushMessage(title: 'New delivery nearby', data: {'type': 'rider_job', 'id': _orderId}));
    await tester.pumpAndSettle();
    expect(bar(), 0);
    expect(_location(tester, riderRouterProvider), '/');
  });

  testWidgets('rider app: a payout notification opens the Earnings tab', (tester) async {
    final push = FakePush();
    await pumpApp(
      tester,
      size: _phone,
      tokens: const Tokens('a', 'r'),
      app: const RiderApp(),
      extra: {
        'POST /me/devices': (204, null),
        'GET /rider/me': (
          200,
          {'vehicle': 'Motorcycle', 'plate': null, 'coldChain': false, 'status': 'active', 'isOnline': false, 'lastSeenAt': null},
        ),
        'GET /rider/jobs/active': (200, <Object>[]),
        'GET /rider/jobs/returning': (200, <Object>[]),
        'GET /rider/jobs/history': (200, <Object>[]),
        'GET /rider/earnings': (
          200,
          {
            'balanceKobo': 0,
            'earnedKobo': 0,
            'paidKobo': 0,
            'rangeEarnedKobo': 0,
            'rangeDeliveries': 0,
            'entries': <Object>[],
            'payouts': <Object>[],
          },
        ),
      },
      overrides: [pushTransportProvider.overrideWithValue(push)],
    );
    int bar() => tester.widget<WorkspaceFrame>(find.byType(WorkspaceFrame)).index;
    expect(bar(), 0);

    push.tap(const PushMessage(title: 'You were paid', data: {'type': 'rider_earnings', 'id': _orderId}));
    await tester.pumpAndSettle();
    expect(bar(), 2);
    expect(find.text('Owed to you'), findsOneWidget);
  });

  test('notification routes only accept ids that look like ours', () {
    expect(patientPushRoute({'type': 'consult_chat', 'id': _orderId}), '/consults/$_orderId/chat');
    expect(patientPushRoute({'type': 'lab_booking', 'id': _orderId}), '/lab-bookings/$_orderId');
    expect(patientPushRoute({'type': 'refill_plan'}), '/refills');
    expect(patientPushRoute({'type': 'order', 'id': '../admin'}), isNull);
    expect(patientPushRoute({'type': 'partner_order', 'id': _orderId}), isNull);
    expect(partnerPushRoute({'type': 'partner_order', 'id': _orderId}), isNull); // no pharmacy named
    expect(riderPushRoute({'type': 'order', 'id': _orderId}), isNull);
  });
}
