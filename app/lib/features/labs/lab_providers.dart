import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/models.dart';

/// Lab tests matching [q] across active labs (all tests when empty).
final labTestsProvider = FutureProvider.autoDispose.family<List<LabTest>, String>((ref, q) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/labs/tests', query: {if (q.trim().isNotEmpty) 'q': q.trim()});
  return [for (final r in rows) LabTest.fromJson(r as Json)];
});

final labBookingsProvider = FutureProvider.autoDispose<List<LabBooking>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/lab-bookings');
  return [for (final r in rows) LabBooking.fromJson(r as Json)];
});

final labBookingProvider = FutureProvider.autoDispose.family<LabBooking, String>(
  (ref, id) async => LabBooking.fromJson(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/lab-bookings/$id')),
);

final labResultsProvider = FutureProvider.autoDispose.family<List<LabResult>, String>((ref, id) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/lab-bookings/$id/results');
  return [for (final r in rows) LabResult.fromJson(r as Json)];
});

/// Progress of a paid booking, in order.
const labSteps = ['confirmed', 'sample_collected', 'processing', 'results_ready'];

String labStepLabel(String status) => switch (status) {
  'confirmed' => 'Booked',
  'sample_collected' => 'Sample collected',
  'processing' => 'In the lab',
  'results_ready' => 'Results ready',
  _ => status,
};
