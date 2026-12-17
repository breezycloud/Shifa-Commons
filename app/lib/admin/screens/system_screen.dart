import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/format.dart';
import '../../core/widgets/widgets.dart';
import '../admin_models.dart';
import '../row_card.dart';
import '../admin_providers.dart';
import '../admin_shell.dart';
import '../../core/widgets/actions.dart';

/// Platform events (refund requests, delivery jobs, notifications) that ran out of retries.
class SystemScreen extends ConsumerWidget {
  const SystemScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final api = ref.read(apiClientProvider);
    void refresh() {
      ref.invalidate(failedEventsProvider);
      ref.invalidate(metricsProvider);
    }

    return AdminPage(
      title: 'System',
      subtitle: 'Fix the cause first (e.g. provider down), then retry. Steps that already worked are not repeated.',
      child: asyncList<FailedEvent>(
        ref.watch(failedEventsProvider),
        retry: refresh,
        empty: 'Every platform event was processed',
        data: (list) => ListView.separated(
          padding: const EdgeInsets.fromLTRB(24, 8, 24, 32),
          itemCount: list.length,
          separatorBuilder: (_, _) => const SizedBox(height: 8),
          itemBuilder: (_, i) {
            final e = list[i];
            return RowCard(
              title: Text(e.type.split('.').last),
              subtitle: Text('${watDateTime(e.createdAt)} · ${e.attempts} attempts${e.lastError == null ? '' : ' · ${e.lastError}'}'),
              trailing: FilledButton(
                style: compactButton,
                onPressed: () => runAction(context, () => api.post<void>('/admin/events/${e.id}/retry'), 'Queued again', after: refresh),
                child: const Text('Retry'),
              ),
            );
          },
        ),
      ),
    );
  }
}
