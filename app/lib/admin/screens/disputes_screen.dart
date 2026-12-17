import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../admin_models.dart';
import '../admin_providers.dart';
import '../admin_shell.dart';
import '../../core/widgets/actions.dart';
import 'support_screen.dart';

/// Customers who reported a problem after delivery. Refund in full, or close it as delivered.
class DisputesScreen extends ConsumerWidget {
  const DisputesScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final api = ref.read(apiClientProvider);
    void refresh() {
      ref.invalidate(disputesProvider);
      ref.invalidate(metricsProvider);
    }

    Future<void> resolve(DisputeRow d, String outcome) async {
      final note = await askText(
        context,
        title: outcome == 'refunded' ? 'Refund ${naira(d.totalKobo)} in full?' : 'Close without a refund?',
        label: 'What you found (the customer sees this on the order)',
        minLength: 5,
        maxLines: 3,
        confirm: outcome == 'refunded' ? 'Refund' : 'Close',
      );
      if (note == null || !context.mounted) return;
      await runAction(
        context,
        () => api.post<void>('/admin/orders/${d.orderId}/resolve-dispute', body: {'outcome': outcome, 'note': note}),
        outcome == 'refunded' ? 'Refund requested' : 'Dispute closed',
        after: refresh,
      );
    }

    return AdminPage(
      title: 'Disputes',
      subtitle: 'Oldest first. Open the order to see the full timeline before deciding.',
      child: asyncList<DisputeRow>(
        ref.watch(disputesProvider),
        retry: refresh,
        empty: 'No open disputes',
        data: (list) => ListView(
          padding: const EdgeInsets.fromLTRB(24, 8, 24, 32),
          children: [
            for (final d in list)
              Padding(
                padding: const EdgeInsets.only(bottom: 12),
                child: SurfaceCard(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Row(
                        children: [
                          Expanded(child: Text('${orderRef(d.orderId)} · ${d.pharmacyName}', style: context.text.titleMedium)),
                          Text('${naira(d.totalKobo)} · ${ago(d.createdAt)}', style: TextStyle(color: context.colors.muted)),
                        ],
                      ),
                      const SizedBox(height: 6),
                      Text('"${d.reason}"'),
                      const SizedBox(height: 10),
                      Wrap(
                        spacing: 8,
                        children: [
                          TextButton(onPressed: () => openOrder(context, d.orderId), child: const Text('Open order')),
                          OutlinedButton(style: compactOutlined, onPressed: () => resolve(d, 'completed'), child: const Text('Close, no refund')),
                          FilledButton(style: compactButton, onPressed: () => resolve(d, 'refunded'), child: const Text('Refund in full')),
                        ],
                      ),
                    ],
                  ),
                ),
              ),
          ],
        ),
      ),
    );
  }
}
