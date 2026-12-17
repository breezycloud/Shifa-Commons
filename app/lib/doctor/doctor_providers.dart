import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:intl/intl.dart';

import '../core/api/api_client.dart';
import '../core/api/models.dart';
import '../core/format.dart';
import 'doctor_models.dart';

final myDoctorsProvider = FutureProvider.autoDispose<List<MyDoctor>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/partner/doctors/mine');
  return [for (final r in rows) MyDoctor.fromJson(r as Json)];
});

/// The doctor a workspace route belongs to, or null if this account cannot work as them.
final doctorProvider = FutureProvider.autoDispose.family<MyDoctor?, String>((ref, id) async {
  final all = await ref.watch(myDoctorsProvider.future);
  return all.where((d) => d.id == id && d.canWork).firstOrNull;
});

final _day = DateFormat('yyyy-MM-dd');

/// Consults for an inclusive Abuja date range, soonest first.
final doctorConsultsProvider = FutureProvider.autoDispose.family<List<DoctorConsult>, (String, DateTime, DateTime)>((ref, key) async {
  final (doctorId, from, to) = key;
  final rows = await ref
      .read(apiClientProvider)
      .get<List<dynamic>>('/partner/doctors/$doctorId/consults', query: {'from': _day.format(from), 'to': _day.format(to)});
  return [for (final r in rows) DoctorConsult.fromJson(r as Json)];
});

/// One consult, found in a wide window around today (the API has no single-consult read for doctors).
final doctorConsultProvider = FutureProvider.autoDispose.family<DoctorConsult?, (String, String)>((ref, key) async {
  final (doctorId, consultId) = key;
  final today = watToday();
  final all = await ref.watch(
    doctorConsultsProvider((doctorId, today.subtract(const Duration(days: 60)), today.add(const Duration(days: 120)))).future,
  );
  return all.where((c) => c.id == consultId).firstOrNull;
});

final availabilityProvider = FutureProvider.autoDispose.family<List<AvailabilityWindow>, String>((ref, doctorId) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/partner/doctors/$doctorId/availability');
  return [for (final r in rows) AvailabilityWindow.fromJson(r as Json)];
});
