import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/models.dart';

final prescriptionsProvider = FutureProvider.autoDispose<List<Prescription>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/prescriptions');
  return [for (final r in rows) Prescription.fromJson(r as Json)];
});
