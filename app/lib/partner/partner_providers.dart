import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:intl/intl.dart';

import '../core/api/api_client.dart';
import '../core/api/models.dart';
import 'partner_models.dart';

final myPharmaciesProvider = FutureProvider.autoDispose<List<MyPharmacy>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/partner/pharmacies/mine');
  return [for (final r in rows) MyPharmacy.fromJson(r as Json)];
});

/// The pharmacy a workspace route belongs to, or null if this user cannot work there.
final pharmacyProvider = FutureProvider.autoDispose.family<MyPharmacy?, String>((ref, id) async {
  final all = await ref.watch(myPharmaciesProvider.future);
  return all.where((p) => p.id == id && p.canWork).firstOrNull;
});

final partnerOrdersProvider = FutureProvider.autoDispose.family<List<PartnerOrder>, String>((ref, pharmacyId) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/partner/pharmacies/$pharmacyId/orders');
  return [for (final r in rows) PartnerOrder.fromJson(r as Json)];
});

final rxQueueProvider = FutureProvider.autoDispose.family<List<RxQueueItem>, String>((ref, pharmacyId) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/partner/pharmacies/$pharmacyId/prescriptions/queue');
  return [for (final r in rows) RxQueueItem.fromJson(r as Json)];
});

final listingsProvider = FutureProvider.autoDispose.family<List<Listing>, (String, String)>((ref, key) async {
  final (pharmacyId, q) = key;
  final rows = await ref
      .read(apiClientProvider)
      .get<List<dynamic>>('/partner/pharmacies/$pharmacyId/listings', query: {if (q.trim().isNotEmpty) 'q': q.trim()});
  return [for (final r in rows) Listing.fromJson(r as Json)];
});

final catalogueProvider = FutureProvider.autoDispose.family<List<CatalogueItem>, (String, String)>((ref, key) async {
  final (pharmacyId, q) = key;
  final rows = await ref
      .read(apiClientProvider)
      .get<List<dynamic>>('/partner/pharmacies/$pharmacyId/catalogue', query: {if (q.trim().isNotEmpty) 'q': q.trim()});
  return [for (final r in rows) CatalogueItem.fromJson(r as Json)];
});

/// Earnings of a pharmacy, doctor or lab (`kind`: pharmacy, doctor, lab) for an inclusive Abuja date range.
final statementProvider = FutureProvider.autoDispose.family<Statement, (String, String, DateTime, DateTime)>((ref, key) async {
  final (kind, vendorId, from, to) = key;
  final f = DateFormat('yyyy-MM-dd');
  return Statement.fromJson(
    await ref
        .read(apiClientProvider)
        .get<Map<String, dynamic>>('/partner/$kind/$vendorId/earnings', query: {'from': f.format(from), 'to': f.format(to)}),
  );
});

final staffProvider = FutureProvider.autoDispose.family<List<StaffMember>, String>((ref, pharmacyId) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/partner/pharmacies/$pharmacyId/staff');
  return [for (final r in rows) StaffMember.fromJson(r as Json)];
});
