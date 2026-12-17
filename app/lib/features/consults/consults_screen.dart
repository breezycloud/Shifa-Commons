import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'consult_providers.dart';

class ConsultsScreen extends ConsumerWidget {
  const ConsultsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final consults = ref.watch(consultsProvider);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Consultations'),
      floatingActionButton: FloatingActionButton.extended(
        onPressed: () => context.push('/doctors'),
        icon: const Icon(Icons.add_rounded),
        label: const Text('Book'),
      ),
      body: consults.when(
        skipLoadingOnRefresh: true,
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(consultsProvider),
        ),
        data: (list) {
          if (list.isEmpty) {
            return MessageView(
              icon: Icons.medical_services_outlined,
              title: 'No consultations yet',
              body: 'Chat or meet with a licensed doctor, usually the same day.',
              actionLabel: 'Find a doctor',
              onAction: () => context.push('/doctors'),
            );
          }
          final upcoming = list.where((c) => c.upcoming).toList()..sort((a, b) => a.startsAt.compareTo(b.startsAt));
          final past = list.where((c) => !c.upcoming).toList();
          return RefreshIndicator(
            onRefresh: () async => ref.invalidate(consultsProvider),
            child: Center(
              child: ConstrainedBox(
                constraints: const BoxConstraints(maxWidth: 640),
                child: ListView(
                  padding: const EdgeInsets.fromLTRB(16, 8, 16, 96),
                  children: [
                    if (upcoming.isNotEmpty) ...[const SectionHeader('Upcoming'), for (final c in upcoming) ConsultTile(consult: c)],
                    if (past.isNotEmpty) ...[const SizedBox(height: 12), const SectionHeader('Past'), for (final c in past) ConsultTile(consult: c)],
                  ],
                ),
              ),
            ),
          );
        },
      ),
    );
  }
}

class ConsultTile extends StatelessWidget {
  const ConsultTile({super.key, required this.consult});
  final Consult consult;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final x = consult;
    return Padding(
      padding: const EdgeInsets.only(bottom: 10),
      child: SurfaceCard(
        onTap: () => context.push('/consults/${x.id}'),
        child: Row(
          children: [
            Icon(switch (x.mode) {
              'video' => Icons.videocam_outlined,
              'chat' => Icons.chat_bubble_outline_rounded,
              _ => Icons.local_hospital_outlined,
            }, color: c.muted),
            const SizedBox(width: 12),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(x.doctorName, style: context.text.titleMedium),
                  Text('${x.specialty} · ${watDateTime(x.startsAt)}', style: TextStyle(color: c.muted, fontSize: 13)),
                ],
              ),
            ),
            StatusPill(humanStatus(x.status), tone: StatusPill.toneFor(x.status)),
          ],
        ),
      ),
    );
  }
}
