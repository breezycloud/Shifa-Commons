import 'dart:async';

import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_riverpod/misc.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:go_router/go_router.dart';
import 'package:healthmarket/core/api/api_client.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/core/local_flags.dart';
import 'package:healthmarket/core/map_tiles.dart';
import 'package:healthmarket/core/realtime/hub_client.dart';
import 'package:healthmarket/main.dart';
import 'package:healthmarket/router.dart';

import 'fakes.dart';

export 'fakes.dart';

const _me = {
  'id': 'u1',
  'phone': '+2348031234567',
  'email': null,
  'fullName': 'Amina Bello',
  'dateOfBirth': null,
  'sex': null,
  'roles': ['customer'],
};
const _pharmacy = {
  'id': 'p1',
  'name': 'Wuse Care Pharmacy',
  'area': 'Wuse II',
  'addressLine': '12 Aminu Kano Crescent',
  'isOpen24h': true,
  'rating': 0.0,
  'ratingCount': 0,
  'lat': 9.07,
  'lng': 7.47,
  'distanceKm': 0.2,
};

/// Device flags that say every first-run guide and explainer has been seen, so other tests start on the real screen.
class SeenEverything implements LocalFlags {
  @override
  Future<bool> get(String key) async => true;
  @override
  Future<void> set(String key, bool value) async {}
}

/// Boots the whole app against [FakeApi] at [size]; signed in when [tokens] is given.
Future<FakeApi> pumpApp(
  WidgetTester tester, {
  required Size size,
  Tokens? tokens,
  Map<String, (int, Object?)> extra = const {},
  Widget app = const HealthMarketApp(),
  List<Override> overrides = const [],
  LocalFlags? flags,
}) async {
  tester.view.physicalSize = size;
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.reset);

  final api = FakeApi({
    'GET /me': (200, _me),
    'GET /me/addresses': (200, <Object>[]),
    'GET /orders': (200, {'items': <Object>[], 'next': null}),
    'GET /pharmacies/nearby': (200, [_pharmacy]),
    ...extra,
  });
  final store = MemoryTokenStore(tokens);
  final dio = Dio(BaseOptions(baseUrl: 'http://test/api/v1'))..httpClientAdapter = api;
  await tester.pumpWidget(
    ProviderScope(
      overrides: [
        tokenStoreProvider.overrideWithValue(store),
        hubClientProvider.overrideWithValue(HubClient(accessToken: () async => null)), // no sockets in widget tests
        mapTilesEnabledProvider.overrideWithValue(false), // no tile downloads in widget tests
        localFlagsProvider.overrideWithValue(flags ?? SeenEverything()), // first-run guides are tested on their own
        ...overrides,
        apiClientProvider.overrideWith((ref) => ApiClient(store, onSessionExpired: () => ref.read(sessionExpiredProvider.notifier).fire(), dio: dio)),
      ],
      child: app,
    ),
  );
  await tester.pumpAndSettle();
  return api;
}

/// Pushes [location] on the app's router, as a tap on a link would.
Future<void> goTo(WidgetTester tester, String location, {Object? extra, Provider<GoRouter>? router}) async {
  final container = ProviderScope.containerOf(tester.element(find.byType(MaterialApp)));
  unawaited(container.read(router ?? routerProvider).push(location, extra: extra));
  await tester.pumpAndSettle();
}
