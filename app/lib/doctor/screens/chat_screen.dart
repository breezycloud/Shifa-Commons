import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/format.dart';
import '../../features/consults/consult_chat_screen.dart';
import '../doctor_providers.dart';

/// The doctor's side of the consult chat.
class DoctorChatScreen extends ConsumerWidget {
  const DoctorChatScreen({super.key, required this.doctorId, required this.consultId});
  final String doctorId, consultId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final x = ref.watch(doctorConsultProvider((doctorId, consultId))).value;
    final opens = x?.startsAt.subtract(const Duration(minutes: 10));
    final canWrite = x != null && (x.status == 'confirmed' || x.status == 'in_progress') && !DateTime.now().isBefore(opens!);
    return ConsultChatView(
      consultId: consultId,
      viewerRole: 'doctor',
      peerLabel: 'Patient',
      title: x?.patient ?? 'Chat',
      canWrite: canWrite,
      closedNote: x == null ? null : (x.status == 'confirmed' ? 'You can write from ${watTime(opens!)}.' : 'This consultation has ended.'),
      emptyBody: 'Nothing has been said yet. The patient can write from 10 minutes before the start.',
    );
  }
}
