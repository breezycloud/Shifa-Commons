import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:intl/intl.dart';

import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/payout/payout_models.dart';
import '../../core/payout/payout_screen.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../partner_providers.dart';

/// What the platform owes a pharmacy, doctor or lab for a period: takings after commission, less refunds.
class EarningsScreen extends ConsumerStatefulWidget {
  const EarningsScreen({super.key, this.kind = 'pharmacy', required this.vendorId});

  /// `pharmacy`, `doctor` or `lab`: the API's vendor kinds.
  final String kind;
  final String vendorId;

  @override
  ConsumerState<EarningsScreen> createState() => _EarningsScreenState();
}

class _EarningsScreenState extends ConsumerState<EarningsScreen> {
  late DateTimeRange _range = _thisMonth();

  static DateTimeRange _thisMonth() {
    final today = watToday();
    return DateTimeRange(start: DateTime(today.year, today.month), end: today);
  }

  Future<void> _pick() async {
    final today = watToday();
    final picked = await showDateRangePicker(
      context: context,
      initialDateRange: _range,
      firstDate: DateTime(today.year - 2),
      lastDate: today,
      helpText: 'Earnings period',
    );
    if (picked != null) setState(() => _range = picked);
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final statement = ref.watch(statementProvider((widget.kind, widget.vendorId, _range.start, _range.end)));
    final (takings, sale) = switch (widget.kind) {
      'doctor' => ('Consult fees after commission', 'Consult'),
      'lab' => ('Bookings after commission', 'Lab booking'),
      _ => ('Sales after commission', 'Sale'),
    };
    final f = DateFormat('d MMM yyyy');
    return ListView(
      padding: const EdgeInsets.fromLTRB(16, 12, 16, 24),
      children: [
        PayoutAccountCard(kind: widget.kind, vendorId: widget.vendorId),
        const SizedBox(height: 12),
        Row(
          children: [
            Expanded(child: Text('${f.format(_range.start)} – ${f.format(_range.end)}', style: context.text.titleMedium)),
            TextButton.icon(onPressed: _pick, icon: const Icon(Icons.date_range_outlined), label: const Text('Change')),
          ],
        ),
        const SizedBox(height: 8),
        statement.when(
          loading: () => const LoadingView(),
          error: (e, _) => MessageView(
            icon: Icons.wifi_off_rounded,
            title: ApiException.from(e).message,
            actionLabel: 'Try again',
            onAction: () => ref.invalidate(statementProvider),
          ),
          data: (s) => Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Wrap(
                spacing: 12,
                runSpacing: 12,
                children: [
                  _Stat(label: 'Earned', value: naira(s.creditsKobo), hint: takings),
                  _Stat(label: 'Refunded', value: naira(s.debitsKobo), hint: 'Taken back for refunds'),
                  _Stat(label: 'Net', value: naira(s.netKobo), hint: 'Owed to you', strong: true),
                ],
              ),
              const SizedBox(height: 20),
              const SectionHeader('Entries'),
              if (s.lines.isEmpty)
                Padding(
                  padding: const EdgeInsets.symmetric(vertical: 16),
                  child: Text('Nothing earned or refunded in this period.', style: TextStyle(color: c.muted)),
                )
              else
                SurfaceCard(
                  padding: EdgeInsets.zero,
                  child: Column(
                    children: [
                      for (final (i, l) in s.lines.indexed) ...[
                        if (i > 0) Divider(height: 1, color: c.line),
                        ListTile(
                          leading: Icon(l.isCredit ? Icons.south_west_rounded : Icons.north_east_rounded, color: l.isCredit ? c.success : c.danger),
                          title: Text(l.memo.isEmpty ? (l.isCredit ? sale : 'Refund') : l.memo),
                          subtitle: Text(watDateTime(l.at)),
                          trailing: Text(
                            '${l.isCredit ? '+' : '−'}${naira(l.amountKobo)}',
                            style: TextStyle(fontWeight: FontWeight.w700, color: l.isCredit ? c.ink : c.danger),
                          ),
                        ),
                      ],
                    ],
                  ),
                ),
            ],
          ),
        ),
      ],
    );
  }
}

class _Stat extends StatelessWidget {
  const _Stat({required this.label, required this.value, required this.hint, this.strong = false});
  final String label, value, hint;
  final bool strong;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return ConstrainedBox(
      constraints: const BoxConstraints(minWidth: 180),
      child: SurfaceCard(
        color: strong ? c.ink : null,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(label, style: TextStyle(color: strong ? c.onInk.withValues(alpha: 0.8) : c.muted)),
            const SizedBox(height: 4),
            Text(
              value,
              style: context.text.headlineSmall?.copyWith(color: strong ? c.onInk : c.ink, fontWeight: FontWeight.w800),
            ),
            Text(hint, style: TextStyle(color: strong ? c.onInk.withValues(alpha: 0.7) : c.muted, fontSize: 12)),
          ],
        ),
      ),
    );
  }
}

/// Where this vendor's money is paid: the saved account (and whether it is held for a name check), or a prompt to add one.
class PayoutAccountCard extends ConsumerWidget {
  const PayoutAccountCard({super.key, required this.kind, required this.vendorId});
  final String kind, vendorId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final paths = PayoutPaths.vendor(kind, vendorId);
    final account = ref.watch(payoutAccountProvider(paths.account));
    if (account.isLoading && !account.hasValue) return const SizedBox.shrink();
    final saved = account.value;
    final heading = switch (kind) {
      'doctor' => 'Where should we pay your consult fees?',
      'lab' => 'Where should we pay your lab bookings?',
      _ => 'Where should we pay your sales?',
    };
    final needs = saved == null || !saved.settling;
    return SurfaceCard(
      key: const Key('payout-card'),
      color: needs ? c.warning.withValues(alpha: 0.16) : null,
      onTap: () => Navigator.of(context).push(MaterialPageRoute<void>(
        builder: (_) => PayoutScreen(
          paths: paths,
          heading: heading,
          intro: 'Use the account of your business, or your own. We ask the bank who owns it, so you can check before saving. Each payment is split automatically: your share goes to this account, Shifa keeps its commission.',
          heldNote: 'The name on this account does not look like your business name. Operations will check it. Until then payments are held by Shifa, not lost.',
        ),
      )),
      child: Row(
        children: [
          Container(
            width: 44,
            height: 44,
            decoration: BoxDecoration(color: needs ? c.surface : c.primarySoft, borderRadius: BorderRadius.circular(14)),
            child: Center(child: KoraIcon(KoraIcons.bank, size: 22, color: c.ink)),
          ),
          const SizedBox(width: 14),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  saved == null ? 'Add your payout account' : (saved.settling ? 'Paid to ${saved.bankName} •••• ${saved.last4}' : 'Waiting for a name check'),
                  style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 15.5),
                ),
                Text(
                  saved == null
                      ? 'Until you add one, payments are held by Shifa.'
                      : (saved.settling ? 'Tap to change or remove it.' : '${saved.bankName} •••• ${saved.last4}. Payments are held until operations accepts it.'),
                  style: TextStyle(color: c.muted, fontSize: 13),
                ),
              ],
            ),
          ),
          KoraIcon(KoraIcons.chevron, size: 18, color: c.muted),
        ],
      ),
    );
  }
}
