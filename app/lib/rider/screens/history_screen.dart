import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../rider_models.dart';
import '../rider_providers.dart';

/// Completed deliveries with today's and this week's counts (Abuja time).
class HistoryScreen extends ConsumerWidget {
  const HistoryScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    return ref
        .watch(historyProvider)
        .when(
          loading: () => const LoadingView(),
          error: (e, _) => MessageView(
            icon: Icons.wifi_off_rounded,
            title: ApiException.from(e).message,
            actionLabel: 'Try again',
            onAction: () => ref.invalidate(historyProvider),
          ),
          data: (jobs) {
            if (jobs.isEmpty) {
              return const MessageView(icon: Icons.history_rounded, title: 'No deliveries yet', body: 'Completed deliveries appear here.');
            }
            final today = watToday();
            final weekStart = today.subtract(Duration(days: today.weekday - 1));
            DateTime day(DateTime t) {
              final w = toWat(t);
              return DateTime(w.year, w.month, w.day);
            }

            final todayJobs = jobs.where((j) => day(j.deliveredAt) == today).toList();
            final weekJobs = jobs.where((j) => !day(j.deliveredAt).isBefore(weekStart)).toList();
            double km(List<DeliveredJob> l) => l.fold(0, (s, j) => s + j.tripKm);

            return RefreshIndicator(
              onRefresh: () async => ref.invalidate(historyProvider),
              child: ListView(
                padding: const EdgeInsets.fromLTRB(16, 12, 16, 24),
                children: [
                  Row(
                    children: [
                      Expanded(
                        child: _Stat(label: 'Today', count: todayJobs.length, km: km(todayJobs)),
                      ),
                      const SizedBox(width: 12),
                      Expanded(
                        child: _Stat(label: 'This week', count: weekJobs.length, km: km(weekJobs)),
                      ),
                    ],
                  ),
                  const SizedBox(height: 16),
                  SurfaceCard(
                    padding: EdgeInsets.zero,
                    child: Column(
                      children: [
                        for (final (i, j) in jobs.indexed) ...[
                          if (i > 0) Divider(height: 1, color: c.line),
                          ListTile(
                            leading: Icon(Icons.check_circle_outline_rounded, color: c.success),
                            title: Text('${shortRef(j.orderId)} · ${j.pharmacyName}'),
                            subtitle: Text(watDateTime(j.deliveredAt)),
                            trailing: Text('${j.tripKm} km', style: const TextStyle(fontWeight: FontWeight.w600)),
                          ),
                        ],
                      ],
                    ),
                  ),
                ],
              ),
            );
          },
        );
  }
}

class _Stat extends StatelessWidget {
  const _Stat({required this.label, required this.count, required this.km});
  final String label;
  final int count;
  final double km;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return SurfaceCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(label, style: TextStyle(color: c.muted)),
          Text('$count', style: context.text.headlineMedium?.copyWith(fontWeight: FontWeight.w800)),
          Text('deliveries · ${km.toStringAsFixed(1)} km', style: TextStyle(color: c.muted, fontSize: 12)),
        ],
      ),
    );
  }
}
