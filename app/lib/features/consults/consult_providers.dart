import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:intl/intl.dart';

import '../../core/api/api_client.dart';
import '../../core/api/models.dart';
import '../../core/realtime/hub_client.dart';

final doctorsProvider = FutureProvider.autoDispose<List<Doctor>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/doctors');
  return [for (final r in rows) Doctor.fromJson(r as Json)];
});

/// Free slots for one Abuja calendar day.
final slotsProvider = FutureProvider.autoDispose.family<List<Slot>, (String, DateTime)>((ref, key) async {
  final (doctorId, day) = key;
  final rows = await ref
      .read(apiClientProvider)
      .get<List<dynamic>>('/doctors/$doctorId/slots', query: {'date': DateFormat('yyyy-MM-dd').format(day)});
  return [for (final r in rows) Slot.fromJson(r as Json)];
});

final consultsProvider = FutureProvider.autoDispose<List<Consult>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/consults');
  return [for (final r in rows) Consult.fromJson(r as Json)];
});

final consultProvider = FutureProvider.autoDispose.family<Consult, String>(
  (ref, id) async => Consult.fromJson(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/consults/$id')),
);

/// New chat messages pushed over the consult hub while the chat is open.
final consultLiveProvider = StreamProvider.autoDispose.family<ChatMessage, String>(
  (ref, id) => ref.watch(hubClientProvider).subscribe(hub: '/hubs/consult', id: id, target: 'message').map(ChatMessage.fromJson),
);

String consultModeLabel(String mode) => switch (mode) {
  'video' => 'Video call',
  'chat' => 'Chat',
  'in_person' => 'In person',
  _ => mode,
};
