import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/admin/admin_router.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/core/widgets/widgets.dart';
import 'package:healthmarket/main_admin.dart';

import 'support/harness.dart';

const _desk = Size(1400, 1000);

Map<String, Object?> _me(List<String> roles) => {
  'id': 'a1',
  'phone': '+2348000000001',
  'email': null,
  'fullName': 'Dev Admin',
  'dateOfBirth': null,
  'sex': null,
  'roles': roles,
};

const _metrics = {
  'ordersCreated': 12,
  'ordersPaid': 10,
  'gmvKobo': 4520000,
  'commissionKobo': 452000,
  'pendingPharmacies': 1,
  'rxAwaitingReview': 3,
  'openDeliveries': 2,
  'outboxBacklog': 0,
  'failedWebhooks': 0,
  'pendingDoctors': 0,
  'pendingLabs': 0,
  'openDisputes': 1,
  'failedRefunds': 1,
  'reconciliationIssues': 0,
  'failedEvents': 0,
  'awaitingReturn': 1,
};

const _applicant = {
  'id': 'ph1',
  'name': 'Lugbe Care Pharmacy',
  'status': 'pending',
  'pcnPremisesLicence': 'PCN-FCT-T-0061',
  'superintendentPcnNo': 'PCN-AO-0061',
  'area': 'Lugbe',
  'createdAt': '2026-11-03T08:00:00Z',
  'cacNumber': 'RC7700061',
  'superintendentName': 'Pharm. Ada Obi',
  'phoneE164': '+2348031110061',
  'addressLine': 'Plot 3, Airport Road',
  'isOpen24h': false,
  'lat': 8.98,
  'lng': 7.38,
};

Future<FakeApi> _pump(WidgetTester tester, List<String> roles, [Map<String, (int, Object?)> routes = const {}]) => pumpApp(
  tester,
  size: _desk,
  tokens: const Tokens('a', 'r'),
  app: const AdminApp(),
  extra: {'GET /me': (200, _me(roles)), 'GET /admin/metrics/today': (200, _metrics), ...routes},
);

void main() {
  testWidgets('signed out: console sign-in wording', (tester) async {
    await pumpApp(tester, size: _desk, app: const AdminApp());
    expect(find.text('Operations'), findsOneWidget);
    expect(find.textContaining('every action is recorded', findRichText: true), findsNothing);
    expect(find.textContaining('Every action is recorded'), findsOneWidget);
  });

  testWidgets('accounts without a staff role are kept out', (tester) async {
    await _pump(tester, ['customer']);
    expect(find.text('This console is for the operations team'), findsOneWidget);
  });

  testWidgets('admin overview shows today and what needs attention', (tester) async {
    await _pump(tester, ['admin']);
    expect(find.text('Overview'), findsWidgets);
    expect(find.text('₦45,200'), findsOneWidget);
    expect(find.text('Pharmacies to verify'), findsOneWidget);
    expect(find.text('People'), findsOneWidget); // admin-only section
  });

  testWidgets('overview on a phone: cards sit two to a row and fill the width, not one narrow column', (tester) async {
    await _pump(tester, ['admin']);
    tester.view.physicalSize = const Size(390, 900);
    await tester.pumpAndSettle();

    final first = tester.getRect(find.ancestor(of: find.text('Open deliveries'), matching: find.byType(SizedBox)).first);
    final second = tester.getRect(find.ancestor(of: find.text('Coming back to pharmacies'), matching: find.byType(SizedBox)).first);
    expect(second.top, first.top); // same row
    expect(second.left, greaterThan(first.right)); // side by side
    expect(second.right, greaterThan(390 - 44)); // the row reaches the right margin (28 px padding)
    expect(tester.takeException(), isNull);
  });

  testWidgets('approving a pharmacy requires confirming the licence checks', (tester) async {
    final api = await _pump(
      tester,
      ['admin'],
      {
        'GET /admin/pharmacies': (200, [_applicant]),
        'POST /admin/pharmacies/ph1/approve': (204, null),
      },
    );
    await goTo(tester, '/approvals?tab=pharmacies', router: adminRouterProvider);
    expect(find.text('RC7700061'), findsOneWidget);
    expect(find.text('Pharm. Ada Obi (PCN PCN-AO-0061)'), findsOneWidget);

    await tester.tap(find.text('Approve'));
    await tester.pumpAndSettle();
    final cont = find.widgetWithText(FilledButton, 'Continue');
    expect(tester.widget<FilledButton>(cont).onPressed, isNull); // not until the checks are ticked
    await tester.tap(find.byType(Checkbox));
    await tester.pumpAndSettle();
    await tester.tap(cont);
    await tester.pumpAndSettle();
    await tester.tap(find.widgetWithText(FilledButton, 'Approve').last); // no subaccount
    await tester.pumpAndSettle();

    expect(api.calls, contains('POST /admin/pharmacies/ph1/approve'));
    expect((api.bodies['POST /admin/pharmacies/ph1/approve']! as Map)['gatewaySubaccount'], isNull);
  });

  testWidgets('sending an application back needs a reason and can point at documents; turning it down needs one too', (tester) async {
    final api = await _pump(tester, ['admin'], {
      'GET /admin/pharmacies': (200, [_applicant]),
      'GET /admin/applicant-documents': (200, {
        'kinds': ['cac_certificate', 'pcn_premises_licence'],
        'required': ['cac_certificate', 'pcn_premises_licence'],
        'items': <Object>[],
      }),
      'POST /admin/pharmacies/ph1/request-changes': (204, null),
      'POST /admin/pharmacies/ph1/reject': (204, null),
    });
    await goTo(tester, '/approvals?tab=pharmacies', router: adminRouterProvider);

    await tester.tap(find.byKey(const Key('request-changes-ph1')));
    await tester.pumpAndSettle();
    await tester.tap(find.byKey(const Key('review-confirm')));
    await tester.pumpAndSettle();
    expect(api.calls, isNot(contains('POST /admin/pharmacies/ph1/request-changes'))); // no reason yet
    await tester.enterText(find.byKey(const Key('review-reason')), 'The PCN licence photo is blurred. Please send a clear scan.');
    await tester.tap(find.byKey(const Key('review-doc-pcn_premises_licence')));
    await tester.pump();
    await tester.tap(find.byKey(const Key('review-confirm')));
    await tester.pumpAndSettle();
    final body = api.bodies['POST /admin/pharmacies/ph1/request-changes']! as Map;
    expect(body['reason'], contains('blurred'));
    expect(body['documentKinds'], ['pcn_premises_licence']);

    await tester.tap(find.byKey(const Key('reject-ph1')));
    await tester.pumpAndSettle();
    await tester.enterText(find.byKey(const Key('review-reason')), 'The licence number is not on the PCN register.');
    await tester.tap(find.byKey(const Key('review-confirm')));
    await tester.pumpAndSettle();
    expect((api.bodies['POST /admin/pharmacies/ph1/reject']! as Map)['reason'], contains('PCN register'));
  });

  testWidgets('the approval card shows which documents are missing and lets the reviewer open the list', (tester) async {
    await _pump(
      tester,
      ['admin'],
      {
        'GET /admin/pharmacies': (200, [_applicant]),
        'GET /admin/applicant-documents': (200, {
          'kinds': ['cac_certificate', 'pcn_premises_licence', 'superintendent_licence'],
          'required': ['cac_certificate', 'pcn_premises_licence'],
          'items': [
            {'id': 'd1', 'kind': 'cac_certificate', 'fileName': 'cac.pdf', 'contentType': 'application/pdf', 'sizeBytes': 20480, 'uploadedAt': '2026-11-09T08:00:00Z'},
          ],
        }),
      },
    );
    await goTo(tester, '/approvals?tab=pharmacies', router: adminRouterProvider);
    expect(find.text('Missing: PCN premises licence'), findsOneWidget);

    await tester.tap(find.text('Documents'));
    await tester.pumpAndSettle();
    expect(find.textContaining('cac.pdf'), findsOneWidget);
    expect(find.text('View'), findsOneWidget);
    expect(find.text('Remove'), findsNothing); // the reviewer cannot remove what an applicant sent
    expect(find.textContaining('Send '), findsNothing); // nor send on their behalf
  });

  testWidgets('finance staff only see payments and statements, and can retry a failed refund', (tester) async {
    final api = await _pump(
      tester,
      ['finance'],
      {
        'GET /admin/payments/refunds': (
          200,
          [
            {
              'id': 'rf1',
              'payableKind': 'order',
              'payableId': '01a19ff2-008f-7383-9ae5-3a33819ec089',
              'amountKobo': 354050,
              'status': 'failed',
              'reason': 'Order cancelled',
              'lastError': 'Transaction has been fully reversed',
              'createdAt': '2026-11-03T08:00:00Z',
            },
          ],
        ),
        'POST /admin/payments/refunds/rf1/retry': (204, null),
      },
    );
    expect(find.text('Overview'), findsNothing);
    expect(find.text('People'), findsNothing);
    expect(find.text('Statements'), findsOneWidget);
    expect(find.textContaining('Order #9EC089'), findsOneWidget);

    await tester.tap(find.text('Retry'));
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /admin/payments/refunds/rf1/retry'));
  });

  testWidgets('support finds an order and shows its delivery and money', (tester) async {
    await _pump(
      tester,
      ['admin'],
      {
        'GET /admin/orders': (
          200,
          [
            {
              'id': 'o-1',
              'reference': '#9EC089',
              'status': 'delivery_failed',
              'fulfilment': 'delivery',
              'totalKobo': 323600,
              'createdAt': '2026-11-03T08:00:00Z',
              'pharmacyName': 'Wuse Care Pharmacy',
              'customerName': 'Hauwa Musa',
              'customerPhone': '+2348031110060',
            },
          ],
        ),
        'GET /admin/orders/o-1': (
          200,
          {
            'order': {
              'id': 'o-1',
              'reference': '#9EC089',
              'status': 'delivery_failed',
              'fulfilment': 'delivery',
              'createdAt': '2026-11-03T08:00:00Z',
              'subtotalKobo': 240000,
              'deliveryKobo': 80000,
              'serviceFeeKobo': 3600,
              'totalKobo': 323600,
              'deliveryLine': 'Plot 9, Aminu Kano Cres',
              'awaitingReturn': true,
              'retryRequested': false,
              'pharmacyId': 'p1',
              'pharmacyName': 'Wuse Care Pharmacy',
              'pharmacyPhone': '+2348000000101',
              'customerId': 'c1',
              'customerName': 'Hauwa Musa',
              'customerPhone': '+2348031110060',
            },
            'items': [
              {'productName': 'Ibuprofen 400mg', 'qty': 2, 'unitPriceKobo': 120000, 'rxRequired': false},
            ],
            'history': [
              {
                'fromStatus': 'out_for_delivery',
                'toStatus': 'delivery_failed',
                'note': 'The rider could not reach you at the address.',
                'at': '2026-11-03T08:40:00Z',
                'actorName': 'Musa Rider',
              },
            ],
            'delivery': {
              'status': 'failed',
              'riderName': 'Musa Rider',
              'riderPhone': '+2348031110777',
              'assignedAt': '2026-11-03T08:10:00Z',
              'pickedUpAt': '2026-11-03T08:20:00Z',
              'deliveredAt': null,
              'failedReason': 'customer_unreachable',
              'failedNote': null,
              'failedDistanceM': 25,
              'returnedAt': null,
            },
            'payments': [
              {
                'reference': 'hm_abc',
                'status': 'succeeded',
                'amountKobo': 323600,
                'createdAt': '2026-11-03T08:00:00Z',
                'paidAt': '2026-11-03T08:01:00Z',
              },
            ],
            'refunds': <Object>[],
            'dispute': null,
          },
        ),
      },
    );
    await goTo(tester, '/support', router: adminRouterProvider);
    await tester.enterText(find.byType(TextField), '#9ec089');
    await tester.testTextInput.receiveAction(TextInputAction.search);
    await tester.pumpAndSettle();
    await tester.tap(find.text('#9EC089 · Wuse Care Pharmacy'));
    await tester.pumpAndSettle();

    expect(find.text('Order #9EC089'), findsOneWidget);
    expect(find.text('25 m from the address'), findsOneWidget);
    expect(find.text('Not yet'), findsOneWidget); // package not back yet
    expect(find.textContaining('by Musa Rider'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  testWidgets('refunding a dispute needs a note for the customer', (tester) async {
    final api = await _pump(
      tester,
      ['admin'],
      {
        'GET /admin/disputes': (
          200,
          [
            {
              'orderId': '01a19ff2-008f-7383-9ae5-3a33819ec089',
              'customerId': 'c1',
              'pharmacyId': 'p1',
              'totalKobo': 323600,
              'reason': 'Wrong strength delivered',
              'createdAt': '2026-11-03T08:00:00Z',
              'pharmacyName': 'Wuse Care Pharmacy',
            },
          ],
        ),
        'POST /admin/orders/01a19ff2-008f-7383-9ae5-3a33819ec089/resolve-dispute': (204, null),
      },
    );
    await goTo(tester, '/disputes', router: adminRouterProvider);
    await tester.tap(find.text('Refund in full'));
    await tester.pumpAndSettle();
    expect(tester.widget<FilledButton>(find.widgetWithText(FilledButton, 'Refund')).onPressed, isNull);
    await tester.enterText(find.byType(TextField), 'Pharmacy confirmed the mix-up');
    await tester.pumpAndSettle();
    await tester.tap(find.widgetWithText(FilledButton, 'Refund'));
    await tester.pumpAndSettle();
    final body = api.bodies['POST /admin/orders/01a19ff2-008f-7383-9ae5-3a33819ec089/resolve-dispute']! as Map;
    expect((body['outcome'], body['note']), ('refunded', 'Pharmacy confirmed the mix-up'));
  });

  testWidgets('list rows with an action button lay out (riders, reconciliation)', (tester) async {
    await _pump(
      tester,
      ['admin'],
      {
        'GET /admin/riders': (
          200,
          [
            {
              'userId': 'r1',
              'fullName': null,
              'phoneE164': '+2348031110777',
              'vehicle': 'Motorcycle',
              'plate': 'ABJ-482KX',
              'coldChain': false,
              'status': 'active',
              'isOnline': true,
              'lastSeenAt': '2026-11-03T08:00:00Z',
            },
          ],
        ),
        'GET /admin/finance/reconciliation/issues': (
          200,
          [
            {'id': 7, 'day': '2026-11-02', 'reference': 'HM-01a19bf0', 'kind': 'missing_at_gateway', 'ourAmount': 2505850, 'gatewayAmount': null},
          ],
        ),
      },
    );
    await goTo(tester, '/riders', router: adminRouterProvider);
    expect(find.text('Suspend'), findsOneWidget);
    expect(tester.takeException(), isNull);

    await goTo(tester, '/payments?tab=reconciliation', router: adminRouterProvider);
    expect(find.text('Resolve'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  testWidgets('rider pay: balances owed first; a payout needs a reference and no more than is owed; finance can open it', (tester) async {
    final api = await _pump(
      tester,
      ['finance'],
      {
        'GET /admin/rider-pay': (
          200,
          [
            {
              'userId': 'r1',
              'fullName': 'Musa Ibrahim',
              'phoneE164': '+2348031110777',
              'status': 'active',
              'balanceKobo': 120000,
              'earnedKobo': 160000,
              'paidKobo': 40000,
              'lastPayoutAt': '2026-11-01T08:00:00Z',
            },
            {
              'userId': 'r2',
              'fullName': null,
              'phoneE164': '+2348031110888',
              'status': 'active',
              'balanceKobo': 0,
              'earnedKobo': 50000,
              'paidKobo': 50000,
              'lastPayoutAt': null,
            },
          ],
        ),
        'POST /admin/rider-pay/r1/payouts': (201, {'id': 'p1', 'amountKobo': 120000, 'balanceKobo': 0}),
      },
    );
    expect(find.text('Rider pay'), findsWidgets); // in the nav and as the page title
    await goTo(tester, '/rider-pay', router: adminRouterProvider);
    expect(find.text('Owed ₦1,200'), findsOneWidget);
    expect(find.text('Settled'), findsOneWidget);
    expect(find.text('Record payout'), findsOneWidget); // nothing to record for the settled rider

    await tester.tap(find.text('Record payout'));
    await tester.pumpAndSettle();
    await tester.tap(find.widgetWithText(FilledButton, 'Record payout').last);
    await tester.pumpAndSettle();
    expect(find.text('At least 3 characters'), findsOneWidget);
    expect(api.calls, isNot(contains('POST /admin/rider-pay/r1/payouts')));

    await tester.enterText(find.widgetWithText(TextFormField, 'Payout recipient'), 'RCP_test0042');
    await tester.enterText(find.widgetWithText(TextFormField, 'Amount sent (₦)'), '1,500');
    await tester.enterText(find.widgetWithText(TextFormField, 'Transfer reference'), 'TRF-0042');
    await tester.tap(find.widgetWithText(FilledButton, 'Record payout').last);
    await tester.pumpAndSettle();
    expect(find.textContaining('More than the ₦1,200 owed'), findsOneWidget);

    await tester.enterText(find.widgetWithText(TextFormField, 'Amount sent (₦)'), '1200');
    await tester.tap(find.widgetWithText(FilledButton, 'Record payout').last);
    await tester.pumpAndSettle();
    final body = api.bodies['POST /admin/rider-pay/r1/payouts']! as Map;
    expect(
      (body['amountKobo'], body['reference'], body['recipientCode']),
      (null, 'TRF-0042', 'RCP_test0042'),
    ); // the whole balance: let the server pay what is owed now
  });

  testWidgets('a turned-down application can be reopened with a note; a vendor payout name that differs can be accepted', (tester) async {
    final api = await _pump(tester, ['admin'], {
      'GET /admin/pharmacies': (200, [
        {..._applicant, 'status': 'rejected', 'reviewReason': 'Licence not on the register.', 'payoutSummary': 'check|GTBank|6789|SOMEONE ELSE'},
      ]),
      'POST /admin/pharmacies/ph1/reopen': (204, null),
      'POST /admin/pharmacies/ph1/payout-account/accept-name': (204, null),
    });
    await goTo(tester, '/approvals?tab=pharmacies', router: adminRouterProvider);
    await tester.tap(find.text('Not approved'));
    await tester.pumpAndSettle();
    expect(find.textContaining('GTBank ••6789 · SOMEONE ELSE'), findsOneWidget);

    await tester.tap(find.byKey(const Key('reopen-ph1')));
    await tester.pumpAndSettle();
    await tester.enterText(find.byKey(const Key('review-reason')), 'The register was out of date. Please resend your licence.');
    await tester.tap(find.byKey(const Key('review-confirm')));
    await tester.pumpAndSettle();
    expect((api.bodies['POST /admin/pharmacies/ph1/reopen']! as Map)['reason'], contains('out of date'));

    await tester.tap(find.byKey(const Key('accept-name-ph1')));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Accept').last);
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /admin/pharmacies/ph1/payout-account/accept-name'));
  });

  testWidgets('a rider whose bank name differs can be accepted by operations', (tester) async {
    final api = await _pump(tester, ['admin'], {
      'GET /admin/riders': (200, [
        {
          'userId': 'r1', 'fullName': 'Chidi Okafor', 'phoneE164': '+2348031110777', 'vehicle': 'Motorcycle', 'plate': null, 'coldChain': false, 'status': 'active',
          'isOnline': false, 'lastSeenAt': null, 'bankName': 'GTBank', 'accountLast4': '6789', 'accountName': 'UNRELATED PERSON', 'bankNameMatches': false,
        },
      ]),
      'POST /admin/riders/r1/bank/accept-name': (204, null),
    });
    await goTo(tester, '/riders', router: adminRouterProvider);
    expect(find.textContaining('name differs'), findsOneWidget);
    await tester.tap(find.byKey(const Key('accept-rider-name-r1')));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Accept').last);
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /admin/riders/r1/bank/accept-name'));
  });

  group('payment provider', () {
    Map<String, Object?> state({String active = 'paystack', String label = 'Paystack', bool canSwitch = true, int relink = 0}) => {
      'active': active,
      'activeLabel': label,
      'configured': [
        {'name': 'paystack', 'label': 'Paystack'},
        {'name': 'flutterwave', 'label': 'Flutterwave'},
      ],
      'canSwitch': canSwitch,
      'changedAt': null,
      'openCheckouts': 2,
      'refundsInProgress': 1,
      'vendorsToRelink': relink,
    };

    testWidgets('the platform admin sees the provider and switches it after confirming; finance does not see the tab', (tester) async {
      final api = await _pump(tester, ['admin'], {
        'GET /admin/payments/refunds': (200, <Object>[]),
        'GET /admin/payments/provider': (200, state()),
        'PUT /admin/payments/provider': (200, state(active: 'flutterwave', label: 'Flutterwave', relink: 3)),
      });
      await goTo(tester, '/payments?tab=provider', router: adminRouterProvider);
      expect(find.byKey(const Key('provider-active')), findsOneWidget);
      expect(find.text('Paystack'), findsWidgets);
      expect(find.byKey(const Key('relink-card')), findsNothing);

      await tester.tap(find.byKey(const Key('switch-flutterwave')));
      await tester.pumpAndSettle();
      expect(find.textContaining('2 checkout(s)'), findsOneWidget);   // what a switch leaves behind is spelled out first
      final yes = find.widgetWithText(FilledButton, 'Switch to Flutterwave').last;
      expect(tester.widget<FilledButton>(yes).onPressed, isNull);        // not until the checkbox is ticked
      await tester.tap(find.byType(Checkbox));
      await tester.pumpAndSettle();
      api.routes['GET /admin/payments/provider'] = (200, state(active: 'flutterwave', label: 'Flutterwave', relink: 3));
      await tester.tap(yes);
      await tester.pumpAndSettle();
      expect(api.bodies['PUT /admin/payments/provider'], {'provider': 'flutterwave', 'confirm': true});
      expect(find.text('Flutterwave'), findsWidgets);
      expect(find.byKey(const Key('relink-card')), findsOneWidget);       // vendors on the old provider are flagged
    });

    testWidgets('re-linking vendors reports what was and was not re-linked', (tester) async {
      final api = await _pump(tester, ['admin'], {
        'GET /admin/payments/refunds': (200, <Object>[]),
        'GET /admin/payments/provider': (200, state(active: 'flutterwave', label: 'Flutterwave', relink: 2)),
        'POST /admin/payments/provider/relink-vendors': (
          200,
          {
            'relinked': 1,
            'alreadyCurrent': 0,
            'failed': [
              {'kind': 'pharmacy', 'id': 'ph9', 'message': 'The payment provider would not accept this account for payouts.'},
            ],
          },
        ),
      });
      await goTo(tester, '/payments?tab=provider', router: adminRouterProvider);
      await tester.tap(find.byKey(const Key('relink-vendors')));
      await tester.pumpAndSettle();
      expect(api.calls, contains('POST /admin/payments/provider/relink-vendors'));
      expect(find.text('Not re-linked'), findsOneWidget);
      expect(find.textContaining('would not accept this account'), findsOneWidget);
    });

    testWidgets('a server with one provider says how to be able to switch', (tester) async {
      await _pump(tester, ['admin'], {
        'GET /admin/payments/refunds': (200, <Object>[]),
        'GET /admin/payments/provider': (
          200,
          {
            'active': 'paystack', 'activeLabel': 'Paystack', 'canSwitch': false, 'changedAt': null, 'openCheckouts': 0, 'refundsInProgress': 0, 'vendorsToRelink': 0,
            'configured': [
              {'name': 'paystack', 'label': 'Paystack'},
            ],
            'providers': [
              {'name': 'paystack', 'label': 'Paystack', 'configured': true, 'source': 'server', 'keyHint': '…1111', 'mode': 'live', 'needsWebhookSecret': false, 'hasWebhookSecret': false, 'webhookUrl': 'https://x/api/v1/webhooks/paystack', 'keysChangedAt': null},
            ],
          },
        ),
      });
      await goTo(tester, '/payments?tab=provider', router: adminRouterProvider);
      expect(find.textContaining('Only Paystack has working keys'), findsOneWidget);
      expect(find.byKey(const Key('switch-flutterwave')), findsNothing);
    });

    Map<String, Object?> withKeys({bool paystackSaved = false}) => {
      ...state(),
      'providers': [
        {
          'name': 'paystack', 'label': 'Paystack', 'configured': paystackSaved, 'source': paystackSaved ? 'database' : null, 'keyHint': paystackSaved ? '…1111' : null,
          'mode': paystackSaved ? 'test' : null, 'needsWebhookSecret': false, 'hasWebhookSecret': false, 'webhookUrl': 'https://api.kora.ng/api/v1/webhooks/paystack', 'keysChangedAt': null,
        },
        {
          'name': 'flutterwave', 'label': 'Flutterwave', 'configured': false, 'source': null, 'keyHint': null, 'mode': null, 'needsWebhookSecret': true, 'hasWebhookSecret': false,
          'webhookUrl': 'https://api.kora.ng/api/v1/webhooks/flutterwave', 'keysChangedAt': null,
        },
      ],
    };

    testWidgets('the admin adds a provider\'s keys: the key is sent once, the answer shows only its last four characters', (tester) async {
      final api = await _pump(tester, ['admin'], {
        'GET /admin/payments/refunds': (200, <Object>[]),
        'GET /admin/payments/provider': (200, withKeys()),
        'PUT /admin/payments/provider/paystack/keys': (200, withKeys(paystackSaved: true)),
      });
      await goTo(tester, '/payments?tab=provider', router: adminRouterProvider);
      expect(find.text('Not set up'), findsWidgets);
      expect(find.textContaining('https://api.kora.ng/api/v1/webhooks/paystack'), findsOneWidget);

      await tester.ensureVisible(find.byKey(const Key('keys-edit-paystack')));
      await tester.tap(find.byKey(const Key('keys-edit-paystack')));
      await tester.pumpAndSettle();
      expect(find.byKey(const Key('keys-hash')), findsNothing);   // Paystack has no separate webhook secret
      await tester.enterText(find.byKey(const Key('keys-secret')), 'sk_test_AAAAAAAAAAAAAAAA1111');
      api.routes['GET /admin/payments/provider'] = (200, withKeys(paystackSaved: true));
      await tester.tap(find.byKey(const Key('keys-save')));
      await tester.pumpAndSettle();
      expect((api.bodies['PUT /admin/payments/provider/paystack/keys'] as Map)['secretKey'], 'sk_test_AAAAAAAAAAAAAAAA1111');
      expect(find.textContaining('…1111'), findsOneWidget);
      expect(find.textContaining('saved here'), findsOneWidget);
      expect(find.textContaining('AAAAAAAAAAAAAAAA'), findsNothing);   // the key is not shown anywhere
    });

    testWidgets('a rejected key shows the provider\'s reason and Flutterwave asks for a webhook secret that can be generated', (tester) async {
      final api = await _pump(tester, ['admin'], {
        'GET /admin/payments/refunds': (200, <Object>[]),
        'GET /admin/payments/provider': (200, withKeys()),
        'PUT /admin/payments/provider/flutterwave/keys': (400, {'title': 'Flutterwave did not accept this key.', 'code': 'key_rejected', 'status': 400}),
      });
      await goTo(tester, '/payments?tab=provider', router: adminRouterProvider);
      await tester.ensureVisible(find.byKey(const Key('keys-edit-flutterwave')));
      await tester.tap(find.byKey(const Key('keys-edit-flutterwave')));
      await tester.pumpAndSettle();
      await tester.enterText(find.byKey(const Key('keys-secret')), 'FLWSECK_TEST-CCCCCCCCCCCCCCCC3333-X');
      await tester.tap(find.byKey(const Key('keys-save')));    // no hash yet: asked for before anything is sent
      await tester.pumpAndSettle();
      expect(find.byKey(const Key('keys-error')), findsOneWidget);
      expect(api.calls, isNot(contains('PUT /admin/payments/provider/flutterwave/keys')));

      await tester.tap(find.byKey(const Key('keys-generate')));
      await tester.pump();
      expect(tester.widget<TextField>(find.byKey(const Key('keys-hash'))).controller!.text.length, 32);
      await tester.tap(find.byKey(const Key('keys-save')));
      await tester.pumpAndSettle();
      expect((api.bodies['PUT /admin/payments/provider/flutterwave/keys'] as Map)['webhookHash'], hasLength(32));
      expect(find.textContaining('did not accept this key'), findsOneWidget);   // stays open with the reason
    });

    testWidgets('keys saved here can be removed after confirming', (tester) async {
      final api = await _pump(tester, ['admin'], {
        'GET /admin/payments/refunds': (200, <Object>[]),
        'GET /admin/payments/provider': (200, withKeys(paystackSaved: true)),
        'DELETE /admin/payments/provider/paystack/keys': (200, withKeys()),
      });
      await goTo(tester, '/payments?tab=provider', router: adminRouterProvider);
      await tester.ensureVisible(find.byKey(const Key('keys-remove-paystack')));
      await tester.tap(find.byKey(const Key('keys-remove-paystack')));
      await tester.pumpAndSettle();
      await tester.tap(find.widgetWithText(FilledButton, 'Remove'));
      await tester.pumpAndSettle();
      expect(api.calls, contains('DELETE /admin/payments/provider/paystack/keys'));
    });

    testWidgets('on a development server the test gateway is on and test keys can still be added', (tester) async {
      await _pump(tester, ['admin'], {
        'GET /admin/payments/refunds': (200, <Object>[]),
        'GET /admin/payments/provider': (
          200,
          {
            'active': 'fake', 'activeLabel': 'Test gateway (no real money)', 'canSwitch': false, 'changedAt': null, 'openCheckouts': 0, 'refundsInProgress': 0, 'vendorsToRelink': 0,
            'configured': [
              {'name': 'fake', 'label': 'Test gateway (no real money)'},
            ],
            'providers': [
              {'name': 'paystack', 'label': 'Paystack', 'configured': false, 'source': null, 'keyHint': null, 'mode': null, 'needsWebhookSecret': false, 'hasWebhookSecret': false, 'webhookUrl': 'https://x/api/v1/webhooks/paystack', 'keysChangedAt': null},
              {'name': 'flutterwave', 'label': 'Flutterwave', 'configured': false, 'source': null, 'keyHint': null, 'mode': null, 'needsWebhookSecret': true, 'hasWebhookSecret': false, 'webhookUrl': 'https://x/api/v1/webhooks/flutterwave', 'keysChangedAt': null},
            ],
          },
        ),
      });
      await goTo(tester, '/payments?tab=provider', router: adminRouterProvider);
      expect(find.textContaining('no real money moves'), findsOneWidget);
      expect(find.byKey(const Key('keys-edit-paystack')), findsOneWidget);
      expect(find.byKey(const Key('keys-edit-flutterwave')), findsOneWidget);
    });

    testWidgets('finance staff do not get the provider tab', (tester) async {
      await _pump(tester, ['finance'], {'GET /admin/payments/refunds': (200, <Object>[])});
      await goTo(tester, '/payments', router: adminRouterProvider);
      expect(find.text('Refunds'), findsWidgets);
      expect(find.text('Provider'), findsNothing);
    });
  });

  testWidgets('registering a rider: the vehicle is picked from a list, and a bicycle has no plate', (tester) async {
    final api = await _pump(tester, ['admin'], {
      'GET /admin/riders': (200, <Object>[]),
      'POST /admin/riders': (201, {'userId': 'r9'}),
    });
    await goTo(tester, '/riders', router: adminRouterProvider);
    await tester.tap(find.text('Register rider'));
    await tester.pumpAndSettle();
    expect(find.byType(DropdownButtonFormField<String>), findsOneWidget);
    expect(find.widgetWithText(TextField, 'Plate number (optional)'), findsOneWidget);

    await tester.tap(find.byKey(const Key('register-vehicle')));
    await tester.pumpAndSettle();
    for (final v in ['Motorcycle', 'Bicycle', 'Tricycle', 'Car', 'Van']) {
      expect(find.text(v), findsWidgets);
    }
    await tester.tap(find.text('Bicycle').last);
    await tester.pumpAndSettle();
    expect(find.widgetWithText(TextField, 'Plate number (optional)'), findsNothing);

    await tester.enterText(find.widgetWithText(TextField, 'Mobile number'), '08031234567');
    await tester.pump();
    await tester.tap(find.widgetWithText(FilledButton, 'Register'));
    await tester.pumpAndSettle();
    final body = api.bodies['POST /admin/riders']! as Map;
    expect(body['vehicle'], 'Bicycle');
    expect(body['plate'], isNull);
  });

  group('integrations', () {
    Map<String, Object?> field(String name, String label, {bool secret = false, bool required = true, String? source, String? value, String? hint, List<String>? choices}) =>
        {'name': name, 'label': label, 'secret': secret, 'required': required, 'source': source, 'value': value, 'hint': hint, 'help': null, 'choices': choices};

    List<Object> all({bool termii = false}) => [
      {
        'id': 'termii', 'label': 'Text messages (Termii)', 'description': 'Sends sign-in codes.', 'configured': termii, 'changedAt': null,
        'fields': [
          field('apiKey', 'API key', secret: true, source: termii ? 'database' : null, hint: termii ? '…1234' : null),
          field('senderId', 'Sender ID', source: termii ? 'database' : null, value: termii ? 'KoraNG' : null),
          field('baseUrl', 'Base URL', source: termii ? 'database' : null, value: termii ? 'https://api.ng.termii.com' : null),
          field('channel', 'Route', required: false, source: 'default', value: 'dnd', choices: ['dnd', 'generic']),
        ],
      },
      {
        'id': 'daily', 'label': 'Video consults (Daily)', 'description': 'Private rooms.', 'configured': false, 'changedAt': null,
        'fields': [field('apiKey', 'API key', secret: true)],
      },
      {
        'id': 'anthropic', 'label': 'Health assistant (Claude)', 'description': 'Answers questions.', 'configured': true, 'changedAt': null,
        'fields': [field('apiKey', 'API key', secret: true, source: 'server', hint: '…0001'), field('model', 'Model', required: false, source: 'default', value: 'claude-opus-5-5')],
      },
    ];

    testWidgets('the admin sees which services are set up, where each value lives, and never a secret', (tester) async {
      await _pump(tester, ['admin'], {'GET /admin/integrations': (200, all())});
      await goTo(tester, '/integrations', router: adminRouterProvider);
      expect(find.text('Text messages (Termii)'), findsOneWidget);
      expect(find.text('Video consults (Daily)'), findsOneWidget);
      expect(find.text('Health assistant (Claude)'), findsOneWidget);
      expect(find.text('Not set up'), findsWidgets);
      expect(find.textContaining('…0001'), findsOneWidget);
      expect(find.textContaining('from the server settings'), findsOneWidget);
    });

    testWidgets('setting up Termii sends only what was typed; a refusal shows the service\'s reason and keeps the dialog open', (tester) async {
      final api = await _pump(tester, ['admin'], {
        'GET /admin/integrations': (200, all()),
        'PUT /admin/integrations/termii': (400, {'title': 'Termii did not accept this API key.', 'code': 'rejected', 'status': 400}),
      });
      await goTo(tester, '/integrations', router: adminRouterProvider);
      await tester.ensureVisible(find.byKey(const Key('integration-edit-termii')));
      await tester.tap(find.byKey(const Key('integration-edit-termii')));
      await tester.pumpAndSettle();
      await tester.enterText(find.byKey(const Key('integration-field-apiKey')), 'TLabcdefghijklmnop1234');
      await tester.enterText(find.byKey(const Key('integration-field-senderId')), 'KoraNG');
      await tester.enterText(find.byKey(const Key('integration-field-baseUrl')), 'https://api.ng.termii.com');
      await tester.tap(find.byKey(const Key('integration-save')));
      await tester.pumpAndSettle();
      final sent = (api.bodies['PUT /admin/integrations/termii'] as Map)['values'] as Map;
      expect(sent['apiKey'], 'TLabcdefghijklmnop1234');
      expect(sent['senderId'], 'KoraNG');
      expect(sent.containsKey('channel'), isFalse);                          // not touched, so not sent
      expect(find.textContaining('did not accept this API key'), findsOneWidget);

      api.routes['PUT /admin/integrations/termii'] = (200, {'state': all(termii: true).first, 'check': 'Termii accepted the key. Credit left: NGN 1250.'});
      api.routes['GET /admin/integrations'] = (200, all(termii: true));
      await tester.tap(find.byKey(const Key('integration-save')));
      await tester.pumpAndSettle();
      expect(find.byKey(const Key('integration-error')), findsNothing);
      expect(find.text('Set up'), findsWidgets);
      expect(find.textContaining('KoraNG'), findsOneWidget);
    });

    testWidgets('the admin chooses where video calls run: built-in or Daily, and the card says which is in force', (tester) async {
      Map<String, Object?> video(String provider, {bool relay = false}) => {
        'id': 'video', 'label': 'Video consults', 'description': 'Where video calls run.', 'configured': true, 'changedAt': null,
        'fields': [
          field('provider', 'Video calls run on', required: false, source: provider == 'daily' ? 'default' : 'database', value: provider, choices: ['daily', 'builtin']),
          field('turnUrls', 'Relay addresses (TURN)', required: false, source: relay ? 'database' : null, value: relay ? 'turn:turn.kora.ng:3478' : null),
          field('turnSecret', 'Relay shared secret', secret: true, required: false, source: relay ? 'database' : null, hint: relay ? '…6789' : null),
        ],
      };
      final api = await _pump(tester, ['admin'], {
        'GET /admin/integrations': (200, [video('daily'), ...all()]),
        'PUT /admin/integrations/video': (200, {'state': video('builtin', relay: true), 'check': 'Built-in video is on. The relay at turn.kora.ng:3478 accepted the secret and can carry calls.'}),
      });
      await goTo(tester, '/integrations', router: adminRouterProvider);
      expect(tester.widget<StatusPill>(find.byKey(const Key('integration-pill-video'))).label, 'Daily, no key: video is off');

      await tester.tap(find.byKey(const Key('integration-edit-video')));
      await tester.pumpAndSettle();
      await tester.tap(find.byKey(const Key('integration-field-provider')));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Built-in (in the app)').last);
      await tester.pumpAndSettle();
      await tester.enterText(find.byKey(const Key('integration-field-turnUrls')), 'turn:turn.kora.ng:3478');
      await tester.enterText(find.byKey(const Key('integration-field-turnSecret')), 'relay-shared-secret-0123456789');
      api.routes['GET /admin/integrations'] = (200, [video('builtin', relay: true), ...all()]);
      await tester.tap(find.byKey(const Key('integration-save')));
      await tester.pumpAndSettle();
      expect((api.bodies['PUT /admin/integrations/video'] as Map)['values'], {'provider': 'builtin', 'turnUrls': 'turn:turn.kora.ng:3478', 'turnSecret': 'relay-shared-secret-0123456789'});
      expect(tester.widget<StatusPill>(find.byKey(const Key('integration-pill-video'))).label, 'Built-in');
      expect(find.textContaining('Built-in (in the app)'), findsOneWidget);
      expect(find.textContaining('relay-shared-secret'), findsNothing);                 // only its last four are ever shown
      expect(find.textContaining('…6789'), findsOneWidget);
    });

    testWidgets('a service can be checked, and saved settings removed after confirming', (tester) async {
      final api = await _pump(tester, ['admin'], {
        'GET /admin/integrations': (200, all(termii: true)),
        'POST /admin/integrations/termii/check': (200, {'ok': true, 'message': 'Termii accepted the key. Credit left: NGN 1250.'}),
        'DELETE /admin/integrations/termii': (200, all().first),
      });
      await goTo(tester, '/integrations', router: adminRouterProvider);
      await tester.ensureVisible(find.byKey(const Key('integration-check-termii')));
      await tester.tap(find.byKey(const Key('integration-check-termii')));
      await tester.pumpAndSettle();
      expect(api.calls, contains('POST /admin/integrations/termii/check'));
      expect(find.textContaining('Credit left'), findsOneWidget);

      await tester.ensureVisible(find.byKey(const Key('integration-remove-termii')));
      await tester.tap(find.byKey(const Key('integration-remove-termii')));
      await tester.pumpAndSettle();
      await tester.tap(find.widgetWithText(FilledButton, 'Remove'));
      await tester.pumpAndSettle();
      expect(api.calls, contains('DELETE /admin/integrations/termii'));
    });

    testWidgets('finance staff do not get the Integrations section', (tester) async {
      await _pump(tester, ['finance'], {'GET /admin/payments/refunds': (200, <Object>[])});
      await goTo(tester, '/payments', router: adminRouterProvider);
      expect(find.text('Integrations'), findsNothing);
    });
  });
}
