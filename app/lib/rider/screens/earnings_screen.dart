import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/widgets.dart';
import 'bank_screen.dart';
import '../rider_bank.dart';
import '../rider_models.dart';
import '../rider_providers.dart';

/// What the rider is owed and has been paid, and which deliveries it came from (last 30 days).
class EarningsScreen extends ConsumerWidget {
  const EarningsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    return ref
        .watch(earningsProvider)
        .when(
          loading: () => const LoadingView(),
          error: (e, _) => MessageView(
            icon: Icons.wifi_off_rounded,
            title: ApiException.from(e).message,
            actionLabel: 'Try again',
            onAction: () => ref.invalidate(earningsProvider),
          ),
          data: (x) => RefreshIndicator(
            onRefresh: () async => ref.invalidate(earningsProvider),
            child: ListView(
              padding: const EdgeInsets.fromLTRB(16, 12, 16, 24),
              children: [
                _PayoutAccountCard(),
                const SizedBox(height: 12),
                SurfaceCard(
                  color: c.ink,
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text('Owed to you', style: TextStyle(color: c.onInk.withValues(alpha: 0.8))),
                      Text(
                        naira(x.balanceKobo),
                        style: context.text.displaySmall?.copyWith(color: c.onInk, fontWeight: FontWeight.w800),
                      ),
                      const SizedBox(height: 4),
                      Text(
                        x.balanceKobo == 0
                            ? 'Nothing waiting. New deliveries add to this.'
                            : 'Operations pays this out to you. You get a message when they do.',
                        style: TextStyle(color: c.onInk.withValues(alpha: 0.8), fontSize: 13),
                      ),
                    ],
                  ),
                ),
                const SizedBox(height: 12),
                Row(
                  children: [
                    Expanded(
                      child: _Stat(label: 'Last 30 days', value: naira(x.rangeEarnedKobo), note: '${x.rangeDeliveries} deliveries'),
                    ),
                    const SizedBox(width: 12),
                    Expanded(
                      child: _Stat(label: 'Paid so far', value: naira(x.paidKobo), note: 'of ${naira(x.earnedKobo)} earned'),
                    ),
                  ],
                ),
                if (x.payouts.isNotEmpty) ...[
                  const SizedBox(height: 16),
                  const SectionHeader('Payouts'),
                  SurfaceCard(
                    padding: EdgeInsets.zero,
                    child: Column(
                      children: [
                        for (final (i, p) in x.payouts.indexed) ...[
                          if (i > 0) Divider(height: 1, color: c.line),
                          ListTile(
                            leading: Icon(Icons.account_balance_wallet_outlined, color: c.success),
                            title: Text('Paid ${naira(p.amountKobo)}'),
                            subtitle: Text('${watDateTime(p.at)} · ${p.reference}'),
                          ),
                        ],
                      ],
                    ),
                  ),
                ],
                const SizedBox(height: 16),
                const SectionHeader('Earned'),
                if (x.entries.isEmpty)
                  const MessageView(
                    icon: Icons.payments_outlined,
                    title: 'No earnings in the last 30 days',
                    body: 'Each completed delivery is added here.',
                  )
                else
                  SurfaceCard(
                    padding: EdgeInsets.zero,
                    child: Column(
                      children: [
                        for (final (i, e) in x.entries.indexed) ...[
                          if (i > 0) Divider(height: 1, color: c.line),
                          ListTile(
                            leading: Icon(
                              e.isDelivery ? Icons.check_circle_outline_rounded : Icons.keyboard_return_rounded,
                              color: e.isDelivery ? c.success : c.muted,
                            ),
                            title: Text('${e.isDelivery ? 'Delivery' : 'Return trip'} · ${shortRef(e.orderId)}'),
                            subtitle: Text(watDateTime(e.at)),
                            trailing: Text('+${naira(e.amountKobo)}', style: const TextStyle(fontWeight: FontWeight.w700)),
                          ),
                        ],
                      ],
                    ),
                  ),
                if (x.entries.any((e) => !e.isDelivery))
                  Padding(
                    padding: const EdgeInsets.only(top: 8),
                    child: Text(
                      'A return trip is paid when you report a delivery you could not complete and bring the package back.',
                      style: TextStyle(color: c.muted, fontSize: 12),
                    ),
                  ),
              ],
            ),
          ),
        );
  }
}

class _Stat extends StatelessWidget {
  const _Stat({required this.label, required this.value, required this.note});
  final String label, value, note;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return SurfaceCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(label, style: TextStyle(color: c.muted)),
          Text(value, style: context.text.titleLarge?.copyWith(fontWeight: FontWeight.w800)),
          Text(note, style: TextStyle(color: c.muted, fontSize: 12)),
        ],
      ),
    );
  }
}

/// Where earnings are paid: the saved account, or a prompt to add one.
class _PayoutAccountCard extends ConsumerWidget {
  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final bank = ref.watch(riderBankProvider);
    if (bank.isLoading && !bank.hasValue) return const SizedBox.shrink();
    final saved = bank.value?.usable == false ? null : bank.value;   // an account from the previous provider counts as not saved
    return SurfaceCard(
      color: saved == null ? c.warning.withValues(alpha: 0.16) : null,
      onTap: () => Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const BankScreen())),
      child: Row(
        children: [
          Container(
            width: 44,
            height: 44,
            decoration: BoxDecoration(color: saved == null ? c.surface : c.primarySoft, borderRadius: BorderRadius.circular(14)),
            child: Center(child: KoraIcon(KoraIcons.bank, size: 22, color: c.ink)),
          ),
          const SizedBox(width: 14),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(saved == null ? 'Add your bank account' : 'Paid to ${saved.bankName} •••• ${saved.last4}', style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 15.5)),
                Text(saved == null ? 'Operations needs it to pay you.' : 'Tap to change or remove it.', style: TextStyle(color: c.muted, fontSize: 13)),
              ],
            ),
          ),
          KoraIcon(KoraIcons.chevron, size: 18, color: c.muted),
        ],
      ),
    );
  }
}
