import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:go_router/go_router.dart';
import 'package:healthmarket/admin/admin_router.dart';
import 'package:healthmarket/core/api/api_client.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/core/cache/public_cache.dart';
import 'package:healthmarket/core/local_flags.dart';
import 'package:healthmarket/core/realtime/hub_client.dart';
import 'package:healthmarket/features/assistant/offline_red_flags.dart';
import 'package:healthmarket/main.dart';
import 'package:healthmarket/main_admin.dart';

import 'support/harness.dart';

class _NetworkErrorAdapter implements HttpClientAdapter {
  _NetworkErrorAdapter(this.inner);
  final FakeApi inner;

  @override
  Future<ResponseBody> fetch(RequestOptions options, Stream<Uint8List>? requestStream, Future<void>? cancelFuture) {
    final key = '${options.method} ${options.uri.path.replaceFirst('/api/v1', '')}';
    if (key == 'POST /assistant/conversations' || key == 'GET /products/popular') {
      throw DioException(requestOptions: options, type: DioExceptionType.connectionError, message: 'Offline');
    }
    return inner.fetch(options, requestStream, cancelFuture);
  }

  @override
  void close({bool force = false}) => inner.close(force: force);
}

void main() {
  group('OfflineRedFlags & PublicCache', () {
    test('detects multilingual emergencies with Unicode diacritics and ignores benign questions', () {
      expect(OfflineRedFlags.detect('Ọmọ mi ń gbọn pẹ̀lú giri')?.category, 'child_fever');
      expect(OfflineRedFlags.detect('ina da ciwon ƙirji sosai')?.category, 'cardiac');
      expect(OfflineRedFlags.detect('nwaanyi dị ime na-agba ọbara')?.category, 'pregnancy');
      expect(OfflineRedFlags.detect('I no fit breathe well')?.category, 'breathing');
      expect(OfflineRedFlags.detect('How do I store insulin in hot weather?'), isNull);
    });

    test('PublicCache allowlists strictly non-PHI keys', () async {
      final cache = StoragePublicCache();
      await expectLater(cache.readJson('patient_prescriptions', (x) => x), throwsArgumentError);
      await expectLater(cache.writeJson('health_profile', {'allergies': 'peanuts'}), throwsArgumentError);
      await cache.writeJson('public_config', {'mode': 'commons'});
      final read = await cache.readJson('public_config', (x) => x as Map);
      expect(read?['mode'], 'commons');
    });
  });

  group('Shifa Commons patient UX upgrades', () {
    testWidgets('Assistant renders dynamic emergency numbers, feedback buttons, New chat, and offline emergency fallback', (tester) async {
      final inner = FakeApi({
        'GET /me': (
          200,
          {
            'id': 'u1',
            'phone': '+2348031234567',
            'email': null,
            'fullName': 'Amina Bello',
            'dateOfBirth': null,
            'sex': null,
            'roles': ['customer'],
          },
        ),
        'GET /me/addresses': (200, <Object>[]),
        'GET /orders': (200, {'items': <Object>[], 'next': null}),
        'GET /pharmacies/nearby': (200, <Object>[]),
        'GET /products/popular': (200, <Object>[]),
        'GET /config/public': (
          200,
          {
            'name': 'Shifa Commons',
            'mode': 'commons',
            'commonsMode': true,
            'emergencyNumbers': ['112', '199'],
            'vouchersEnabled': true,
            'demoMode': false,
          },
        ),
        'POST /assistant/conversations': (201, {'id': 'c-1'}),
        'POST /assistant/conversations/c-1/messages': (
          200,
          {
            'messageId': 42,
            'kind': 'answer',
            'text': 'Dissolve one ORS sachet in 1 litre of safe water [1].',
            'citations': [
              {'index': 1, 'title': 'ORS Guide', 'source': 'FMOH', 'heading': 'Prep'},
            ],
            'emergency': null,
            'offerDoctor': true,
          },
        ),
        'POST /assistant/messages/42/feedback': (204, null),
      });

      final cache = MemoryPublicCache();
      final store = MemoryTokenStore(const Tokens('a', 'r'));
      await tester.pumpWidget(
        ProviderScope(
          overrides: [
            tokenStoreProvider.overrideWithValue(store),
            hubClientProvider.overrideWithValue(HubClient(accessToken: () async => null)),
            localFlagsProvider.overrideWithValue(SeenEverything()),
            publicCacheProvider.overrideWithValue(cache),
            apiClientProvider.overrideWith((ref) {
              final dio = Dio(BaseOptions(baseUrl: 'http://test/api/v1'))..httpClientAdapter = inner;
              return ApiClient(store, onSessionExpired: () {}, dio: dio);
            }),
          ],
          child: const HealthMarketApp(),
        ),
      );
      await tester.pumpAndSettle();

      await tester.tap(find.text('AI Chat').last);
      await tester.pumpAndSettle();

      expect(find.textContaining('In an emergency call 112 or 199.'), findsOneWidget);

      await tester.enterText(find.byType(TextField), 'How do I prepare ORS?');
      await tester.tap(find.byTooltip('Send'));
      await tester.pumpAndSettle();

      expect(find.textContaining('Dissolve one ORS sachet'), findsOneWidget);
      await tester.tap(find.byKey(const Key('feedback-up-42')));
      await tester.pumpAndSettle();
      expect(inner.bodies['POST /assistant/messages/42/feedback'], {'helpful': true});

      await tester.tap(find.byTooltip('New chat'));
      await tester.pumpAndSettle();
      expect(find.textContaining('Dissolve one ORS sachet'), findsNothing);
    });

    testWidgets('Assistant falls back to on-device multilingual red-flag check when offline', (tester) async {
      final inner = FakeApi({
        'GET /me': (
          200,
          {'id': 'u1', 'phone': '+2348031234567', 'fullName': 'Amina Bello', 'roles': ['customer']},
        ),
        'GET /me/addresses': (200, <Object>[]),
        'GET /orders': (200, {'items': <Object>[], 'next': null}),
        'GET /pharmacies/nearby': (200, <Object>[]),
        'GET /config/public': (200, {'emergencyNumbers': ['112']}),
      });
      final store = MemoryTokenStore(const Tokens('a', 'r'));
      await tester.pumpWidget(
        ProviderScope(
          overrides: [
            tokenStoreProvider.overrideWithValue(store),
            hubClientProvider.overrideWithValue(HubClient(accessToken: () async => null)),
            localFlagsProvider.overrideWithValue(SeenEverything()),
            publicCacheProvider.overrideWithValue(MemoryPublicCache()),
            apiClientProvider.overrideWith((ref) {
              final dio = Dio(BaseOptions(baseUrl: 'http://test/api/v1'))..httpClientAdapter = _NetworkErrorAdapter(inner);
              return ApiClient(store, onSessionExpired: () {}, dio: dio);
            }),
          ],
          child: const HealthMarketApp(),
        ),
      );
      await tester.pumpAndSettle();

      await tester.tap(find.text('AI Chat').last);
      await tester.pumpAndSettle();

      await tester.enterText(find.byType(TextField), 'ina da ciwon ƙirji');
      await tester.tap(find.byTooltip('Send'));
      await tester.pumpAndSettle();

      expect(find.text('This could be an emergency'), findsOneWidget);
      expect(find.textContaining('Offline safety check: chest pain'), findsOneWidget);
      expect(find.text('112'), findsOneWidget);
    });

    testWidgets('Checkout supports Commons mode, voucher preview/apply, and program settlement', (tester) async {
      final api = await pumpApp(
        tester,
        size: const Size(430, 900),
        tokens: const Tokens('a', 'r'),
        overrides: [publicCacheProvider.overrideWithValue(MemoryPublicCache())],
        extra: {
          'GET /config/public': (
            200,
            {
              'name': 'Shifa Commons',
              'mode': 'commons',
              'commonsMode': true,
              'vouchersEnabled': true,
              'emergencyNumbers': ['112'],
            },
          ),
          'GET /products/prod1': (
            200,
            {
              'id': 'prod1',
              'genericName': 'Amoxicillin',
              'brandName': null,
              'strength': '500mg',
              'dosageForm': 'capsule',
              'packSize': '15X',
              'description': 'Essential antibiotic.',
              'nafdacNo': null,
              'rxRequired': false,
              'imageUrl': null,
              'category': 'Infection',
            },
          ),
          'GET /products/prod1/offers': (
            200,
            [
              {
                'pharmacyId': 'p1',
                'pharmacyName': 'Community Clinic Dispensary',
                'area': 'Garki',
                'isOpen24h': false,
                'priceKobo': 150000,
                'stockQty': 10,
                'distanceKm': 0.5,
              },
            ],
          ),
          'GET /products/popular': (200, <Object>[]),
          'GET /vouchers/validate': (
            200,
            {'code': 'MATERNAL100', 'programName': 'Abuja Maternal Fund', 'originalKobo': 150000, 'subsidyKobo': 150000, 'dueKobo': 0},
          ),
          'POST /orders': (201, {'id': 'ord-1'}),
          'POST /orders/ord-1/pay': (
            200,
            {
              'paymentId': 'pay-1',
              'reference': 'HM-1',
              'authorizationUrl': 'program://confirmed',
              'amountKobo': 0,
              'status': 'succeeded',
              'subsidyKobo': 150000,
              'totalKobo': 150000,
            },
          ),
          'GET /orders/ord-1': (
            200,
            {
              'id': 'ord-1',
              'pharmacyId': 'p1',
              'pharmacyName': 'Community Clinic Dispensary',
              'status': 'confirmed',
              'fulfilment': 'pickup',
              'deliveryAddress': null,
              'prescriptionId': null,
              'subtotalKobo': 150000,
              'deliveryKobo': 0,
              'serviceFeeKobo': 0,
              'totalKobo': 150000,
              'handoverCode': '1234',
              'createdAt': '2026-12-01T10:00:00Z',
              'items': <Object>[],
              'history': <Object>[],
            },
          ),
        },
      );
      GoRouter.of(tester.element(find.byType(Scaffold).first)).go('/product/prod1');
      await tester.pumpAndSettle();

      await tester.tap(find.text('Buy Now'));
      await tester.pumpAndSettle();

      expect(find.text('Save my card for refills'), findsNothing);
      expect(find.textContaining('Zero Shifa Commons platform fee'), findsOneWidget);

      await tester.enterText(find.byKey(const Key('voucher-code-input')), 'MATERNAL100');
      await tester.tap(find.byKey(const Key('voucher-apply-btn')));
      await tester.pumpAndSettle();

      expect(find.textContaining('Abuja Maternal Fund (MATERNAL100)'), findsOneWidget);

      await tester.tap(find.text('Place order and pay'));
      await tester.pumpAndSettle();

      expect((api.bodies['POST /orders/ord-1/pay'] as Map)['voucherCode'], 'MATERNAL100');
      expect(tester.takeException(), isNull);
    });

    testWidgets('SignIn shows demo chip only when demoMode=true', (tester) async {
      await pumpApp(
        tester,
        size: const Size(390, 844),
        overrides: [publicCacheProvider.overrideWithValue(MemoryPublicCache())],
        extra: {
          'GET /config/public': (200, {'demoMode': true, 'allowInternationalPhones': false}),
        },
      );
      expect(find.byKey(const Key('demo-autofill')), findsOneWidget);
      await tester.tap(find.byKey(const Key('demo-autofill')));
      await tester.pump();
      expect(find.text('0803 118 0001'), findsOneWidget);
    });

    testWidgets('Profile toggles low-data mode and persists locally', (tester) async {
      final flags = MemoryLocalFlags();
      await pumpApp(
        tester,
        size: const Size(390, 844),
        tokens: const Tokens('a', 'r'),
        flags: flags,
        overrides: [publicCacheProvider.overrideWithValue(MemoryPublicCache())],
      );
      await goTo(tester, '/profile');

      await tester.drag(find.byType(ListView), const Offset(0, -400));
      await tester.pumpAndSettle();
      await tester.ensureVisible(find.byKey(const Key('low-data-switch')));
      await tester.pumpAndSettle();
      await tester.tap(find.byKey(const Key('low-data-switch')));
      await tester.pumpAndSettle();
      expect(await flags.get('low_data_mode'), isTrue);
    });
  });

  group('Admin Knowledge & Safety + Vouchers UI', () {
    testWidgets('clinical_reviewer accesses Knowledge & Safety console, approves docs, inspects review & red flags', (tester) async {
      final api = await pumpApp(
        tester,
        size: const Size(1400, 960),
        tokens: const Tokens('a', 'r'),
        app: const AdminApp(),
        overrides: [publicCacheProvider.overrideWithValue(MemoryPublicCache())],
        extra: {
          'GET /me': (
            200,
            {
              'id': 'c1',
              'phone': '+2348000000010',
              'fullName': 'Dr. Reviewer',
              'roles': ['clinical_reviewer'],
            },
          ),
          'GET /admin/assistant/documents': (
            200,
            [
              {
                'id': 'doc-1',
                'title': 'ORS Preparation',
                'source': 'FMOH Standing Orders',
                'locale': 'en-NG',
                'version': 1,
                'status': 'draft',
                'sections': 2,
                'createdAt': '2026-12-01T10:00:00Z',
                'approvedAt': null,
              },
            ],
          ),
          'POST /admin/assistant/documents/doc-1/approve': (204, null),
          'GET /admin/assistant/review': (
            200,
            [
              {
                'messageId': 9,
                'conversationId': 'conv-9',
                'answer': 'I cannot prescribe medicines...',
                'redFlag': null,
                'helpful': false,
                'comment': 'Needed Hausa text',
                'createdAt': '2026-12-01T10:05:00Z',
                'guardrailTriggered': true,
                'engineProvider': 'openai_compatible',
              },
            ],
          ),
          'GET /admin/assistant/red-flags': (
            200,
            {
              'version': '1.0.0',
              'ruleCount': 50,
              'languages': ['en', 'ha'],
              'categories': ['cardiac'],
              'rules': [
                {
                  'id': 'cardiac_ha_01',
                  'category': 'cardiac',
                  'language': 'ha',
                  'reviewStatus': 'community_draft_pending_clinical_review',
                  'pattern': 'ciwon kirji',
                  'advice': 'Garzaya asibiti nan take.',
                },
              ],
            },
          ),
        },
      );

      expect(find.text('Overview'), findsNothing);
      expect(find.text('Payments'), findsNothing);
      expect(find.text('Knowledge & Safety'), findsAtLeastNWidgets(1));
      expect(find.text('ORS Preparation'), findsOneWidget);

      await tester.tap(find.byKey(const Key('kb-approve-doc-1')));
      await tester.pumpAndSettle();
      expect(api.calls, contains('POST /admin/assistant/documents/doc-1/approve'));

      await tester.tap(find.text('Safety review'));
      await tester.pumpAndSettle();
      expect(find.text('Guardrail blocked'), findsOneWidget);
      expect(find.text('openai_compatible'), findsOneWidget);

      await tester.tap(find.text('Red-flag rules'));
      await tester.pumpAndSettle();
      expect(find.text('cardiac_ha_01'), findsOneWidget);
      expect(find.text('Community draft — pending review'), findsOneWidget);
    });

    testWidgets('admin creates a program voucher from Payments -> Vouchers tab', (tester) async {
      final api = await pumpApp(
        tester,
        size: const Size(1400, 960),
        tokens: const Tokens('a', 'r'),
        app: const AdminApp(),
        overrides: [publicCacheProvider.overrideWithValue(MemoryPublicCache())],
        extra: {
          'GET /me': (
            200,
            {'id': 'a1', 'phone': '+2348000000001', 'fullName': 'Dev Admin', 'roles': ['admin']},
          ),
          'GET /admin/metrics/today': (
            200,
            {
              'ordersCreated': 0,
              'ordersPaid': 0,
              'gmvKobo': 0,
              'commissionKobo': 0,
              'pendingPharmacies': 0,
              'rxAwaitingReview': 0,
              'openDeliveries': 0,
              'outboxBacklog': 0,
              'failedWebhooks': 0,
              'pendingDoctors': 0,
              'pendingLabs': 0,
              'openDisputes': 0,
              'failedRefunds': 0,
              'reconciliationIssues': 0,
              'failedEvents': 0,
              'awaitingReturn': 0,
            },
          ),
          'GET /admin/pharmacies': (200, <Object>[]),
          'GET /admin/doctors': (200, <Object>[]),
          'GET /admin/labs': (200, <Object>[]),
          'GET /admin/payments/refunds': (200, <Object>[]),
          'GET /admin/vouchers': (200, <Object>[]),
          'POST /admin/vouchers': (201, {'id': 'v1', 'code': 'RURAL50'}),
        },
      );

      await goTo(tester, '/payments?tab=vouchers', router: adminRouterProvider);
      await tester.tap(find.byKey(const Key('voucher-new-btn')));
      await tester.pumpAndSettle();

      await tester.enterText(find.byKey(const Key('voucher-dialog-code')), 'RURAL50');
      await tester.enterText(find.byKey(const Key('voucher-dialog-program')), 'Rural PHC Fund');
      await tester.tap(find.byKey(const Key('voucher-dialog-save')));
      await tester.pumpAndSettle();

      expect((api.bodies['POST /admin/vouchers'] as Map)['code'], 'RURAL50');
      expect((api.bodies['POST /admin/vouchers'] as Map)['programName'], 'Rural PHC Fund');
    });
  });
}
