import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_error.dart';
import '../../core/config.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/widgets.dart';
import '../../core/widgets/workspace.dart';
import '../admin_providers.dart';
import '../admin_shell.dart';

/// Today's numbers and everything waiting on the team, each linked to where it is handled.
class OverviewScreen extends ConsumerWidget {
  const OverviewScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final metrics = ref.watch(metricsProvider);
    return AdminPage(
      title: 'Overview',
      subtitle: 'Today in Abuja (WAT)',
      actions: [RoundIconButton(svg: KoraIcons.repeat, tooltip: 'Refresh', size: 48, onPressed: () => ref.invalidate(metricsProvider))],
      child: metrics.when(
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(metricsProvider),
        ),
        data: (m) {
          final attention = [
            ('Pharmacies to verify', m.n('pendingPharmacies'), '/approvals?tab=pharmacies'),
            ('Doctors to verify', m.n('pendingDoctors'), '/approvals?tab=doctors'),
            ('Labs to verify', m.n('pendingLabs'), '/approvals?tab=labs'),
            ('Open disputes', m.n('openDisputes'), '/disputes'),
            ('Failed refunds', m.n('failedRefunds'), '/payments?tab=refunds'),
            ('Payment webhooks failing', m.n('failedWebhooks'), '/payments?tab=webhooks'),
            ('Reconciliation issues', m.n('reconciliationIssues'), '/payments?tab=reconciliation'),
            ('Platform events failing', m.n('failedEvents'), '/system'),
          ];
          final c = context.colors;
          final waiting = attention.fold<int>(0, (a, e) => a + e.$2);
          return ListView(
            padding: EdgeInsets.fromLTRB(16, 4, MediaQuery.sizeOf(context).width >= 900 ? 28 : 16, 32),
            children: [
              // The day's headline: sales and what the platform kept, on the dark card.
              Container(
                padding: const EdgeInsets.all(24),
                decoration: BoxDecoration(color: c.ink, borderRadius: BorderRadius.circular(32)),
                child: LayoutBuilder(
                  builder: (context, box) {
                    final stack = box.maxWidth < 520;
                    final sales = _Headline(
                      'Sales today',
                      naira(m.n('gmvKobo')),
                      '${m.n('ordersPaid')} paid of ${m.n('ordersCreated')} orders',
                      c.onInk,
                    );
                    final commission = _Headline('Commission', naira(m.n('commissionKobo')), 'kept by ${AppConfig.brandName}', c.onInk);
                    return stack
                        ? Column(crossAxisAlignment: CrossAxisAlignment.start, children: [sales, const SizedBox(height: 18), commission])
                        : Row(
                            crossAxisAlignment: CrossAxisAlignment.start,
                            children: [
                              Expanded(child: sales),
                              Expanded(child: commission),
                            ],
                          );
                  },
                ),
              ),
              const SizedBox(height: 14),
              LayoutBuilder(
                builder: (context, box) {
                  // As many columns as fit at least 150 px each: two on a phone, more on a desktop. They share the width.
                  const gap = 12.0;
                  final columns = ((box.maxWidth + gap) / (150 + gap)).floor().clamp(1, 4);
                  final width = (box.maxWidth - gap * (columns - 1)) / columns;
                  Widget tile(String label, String value, String svg, Color tone, {String? hint}) => SizedBox(
                    width: width,
                    child: MetricTile(label: label, value: value, svg: svg, tone: tone, hint: hint),
                  );
                  return Wrap(
                    spacing: gap,
                    runSpacing: gap,
                    children: [
                      tile('Open deliveries', '${m.n('openDeliveries')}', KoraIcons.bike, c.primarySoft),
                      tile('Coming back to pharmacies', '${m.n('awaitingReturn')}', KoraIcons.store, c.lilacSoft),
                      tile('Prescriptions awaiting review', '${m.n('rxAwaitingReview')}', KoraIcons.doc, c.accentSoft),
                      tile('Events queued', '${m.n('outboxBacklog')}', KoraIcons.chart, c.primarySoft),
                    ],
                  );
                },
              ),
              const SizedBox(height: 28),
              Row(
                children: [
                  const Expanded(child: SectionHeader('Needs attention')),
                  StatusPill(waiting == 0 ? 'All clear' : '$waiting waiting', tone: waiting == 0 ? Tone.good : Tone.warn),
                ],
              ),
              const SizedBox(height: 8),
              SurfaceCard(
                padding: const EdgeInsets.symmetric(vertical: 6),
                child: Column(
                  children: [
                    for (final (i, (label, count, route)) in attention.indexed) ...[
                      if (i > 0) Divider(height: 1, indent: 72, color: c.line),
                      RowTile(
                        svg: count == 0 ? KoraIcons.check : KoraIcons.alertCircle,
                        tone: count == 0 ? c.success.withValues(alpha: 0.18) : c.warning.withValues(alpha: 0.3),
                        title: label,
                        trailing: Row(
                          mainAxisSize: MainAxisSize.min,
                          children: [
                            Text(
                              '$count',
                              style: TextStyle(fontSize: 17, fontWeight: FontWeight.w700, color: count == 0 ? c.muted : c.ink),
                            ),
                            const SizedBox(width: 8),
                            KoraIcon(KoraIcons.chevron, size: 18, color: c.muted),
                          ],
                        ),
                        onTap: () => context.go(route),
                      ),
                    ],
                  ],
                ),
              ),
            ],
          );
        },
      ),
    );
  }
}

class _Headline extends StatelessWidget {
  const _Headline(this.label, this.value, this.hint, this.color);
  final String label, value, hint;
  final Color color;

  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.start,
    children: [
      Text(
        label.toUpperCase(),
        style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600, letterSpacing: 0.9, color: color.withValues(alpha: 0.65)),
      ),
      const SizedBox(height: 6),
      FittedBox(
        fit: BoxFit.scaleDown,
        alignment: Alignment.centerLeft,
        child: Text(
          value,
          style: TextStyle(fontSize: 38, fontWeight: FontWeight.w800, letterSpacing: -1.2, color: color),
        ),
      ),
      const SizedBox(height: 2),
      Text(hint, style: TextStyle(color: color.withValues(alpha: 0.65), fontSize: 13)),
    ],
  );
}
