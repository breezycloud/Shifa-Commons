import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:intl/intl.dart';

import '../core/api/api_client.dart';
import '../core/api/models.dart';
import '../partner/partner_models.dart' show Statement;
import 'admin_models.dart';

Future<List<Json>> _rows(Ref ref, String path, {Map<String, Object?>? query}) async => [
  for (final r in await ref.read(apiClientProvider).get<List<dynamic>>(path, query: query)) r as Json,
];

final metricsProvider = FutureProvider.autoDispose<TodayMetrics>(
  (ref) async => TodayMetrics(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/admin/metrics/today')),
);

/// Approval queues by status (pending, active, suspended).
final pharmaciesQueueProvider = FutureProvider.autoDispose.family<List<PharmacyApplicant>, String>(
  (ref, status) async => [
    for (final r in await _rows(ref, '/admin/pharmacies', query: {'status': status})) PharmacyApplicant(r),
  ],
);
final doctorsQueueProvider = FutureProvider.autoDispose.family<List<DoctorApplicant>, String>(
  (ref, status) async => [
    for (final r in await _rows(ref, '/admin/doctors', query: {'status': status})) DoctorApplicant(r),
  ],
);
final labsQueueProvider = FutureProvider.autoDispose.family<List<LabApplicant>, String>(
  (ref, status) async => [
    for (final r in await _rows(ref, '/admin/labs', query: {'status': status})) LabApplicant(r),
  ],
);

final ridersProvider = FutureProvider.autoDispose<List<RiderRow>>((ref) async => [for (final r in await _rows(ref, '/admin/riders')) RiderRow(r)]);

final riderPayProvider = FutureProvider.autoDispose<List<RiderBalance>>(
  (ref) async => [for (final r in await _rows(ref, '/admin/rider-pay')) RiderBalance(r)],
);

final disputesProvider = FutureProvider.autoDispose<List<DisputeRow>>(
  (ref) async => [for (final r in await _rows(ref, '/admin/disputes')) DisputeRow(r)],
);

final orderSearchProvider = FutureProvider.autoDispose.family<List<OrderHit>, String>(
  (ref, q) async => q.trim().isEmpty
      ? const []
      : [
          for (final r in await _rows(ref, '/admin/orders', query: {'q': q.trim()})) OrderHit(r),
        ],
);

final adminOrderProvider = FutureProvider.autoDispose.family<AdminOrder, String>(
  (ref, id) async => AdminOrder(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/admin/orders/$id')),
);

final userSearchProvider = FutureProvider.autoDispose.family<List<StaffUser>, String>(
  (ref, q) async => q.trim().length < 4
      ? const []
      : [
          for (final r in await _rows(ref, '/admin/users', query: {'q': q.trim()})) StaffUser(r),
        ],
);

/// '' = everything not yet confirmed by the provider.
final refundsProvider = FutureProvider.autoDispose.family<List<RefundRow>, String>(
  (ref, status) async => [
    for (final r in await _rows(ref, '/admin/payments/refunds', query: {if (status.isNotEmpty) 'status': status})) RefundRow(r),
  ],
);

final reconIssuesProvider = FutureProvider.autoDispose<List<ReconIssue>>(
  (ref) async => [for (final r in await _rows(ref, '/admin/finance/reconciliation/issues')) ReconIssue(r)],
);

final failedWebhooksProvider = FutureProvider.autoDispose<List<FailedWebhook>>(
  (ref) async => [for (final r in await _rows(ref, '/admin/payments/webhooks/failed')) FailedWebhook(r)],
);

final failedEventsProvider = FutureProvider.autoDispose<List<FailedEvent>>(
  (ref) async => [for (final r in await _rows(ref, '/admin/events/failed')) FailedEvent(r)],
);

final vendorsProvider = FutureProvider.autoDispose.family<List<VendorRef>, String>(
  (ref, kind) async => [
    for (final r in await _rows(ref, '/admin/vendors', query: {'kind': kind})) VendorRef(r),
  ],
);

final vendorStatementProvider = FutureProvider.autoDispose.family<Statement, (String, String, DateTime, DateTime)>((ref, key) async {
  final (kind, id, from, to) = key;
  final f = DateFormat('yyyy-MM-dd');
  return Statement.fromJson(
    await ref
        .read(apiClientProvider)
        .get<Map<String, dynamic>>('/admin/finance/vendors/$kind/$id/statement', query: {'from': f.format(from), 'to': f.format(to)}),
  );
});

/// The payment provider that is switched on (admin only).
final paymentProviderProvider = FutureProvider.autoDispose<PaymentProviderState>(
  (ref) async => PaymentProviderState(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/admin/payments/provider')),
);

/// Every outside service and whether it is set up (admin only).
final integrationsProvider = FutureProvider.autoDispose<List<IntegrationInfo>>(
  (ref) async => [
    for (final r in await ref.read(apiClientProvider).get<List<dynamic>>('/admin/integrations')) IntegrationInfo(r as Map<String, dynamic>),
  ],
);

final kbDocumentsProvider = FutureProvider.autoDispose<List<KbDocumentRow>>(
  (ref) async => [for (final r in await _rows(ref, '/admin/assistant/documents')) KbDocumentRow(r)],
);

final safetyReviewProvider = FutureProvider.autoDispose<List<SafetyReviewItem>>(
  (ref) async => [for (final r in await _rows(ref, '/admin/assistant/review')) SafetyReviewItem(r)],
);

final redFlagCatalogProvider = FutureProvider.autoDispose<RedFlagCatalogSummary>(
  (ref) async => RedFlagCatalogSummary(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/admin/assistant/red-flags')),
);

final vouchersProvider = FutureProvider.autoDispose<List<ProgramVoucherRow>>(
  (ref) async => [for (final r in await _rows(ref, '/admin/vouchers')) ProgramVoucherRow(r)],
);
