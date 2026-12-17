import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/actions.dart';
import '../../core/widgets/widgets.dart';
import '../admin_models.dart';
import '../admin_providers.dart';
import '../admin_shell.dart';

/// What each rider is owed. A payout is sent through the payment provider to the rider's saved bank account.
/// The rider is told only after the provider confirms the transfer.
class RiderPayScreen extends ConsumerWidget {
  const RiderPayScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final api = ref.read(apiClientProvider);
    void refresh() => ref.invalidate(riderPayProvider);

    Future<void> pay(RiderBalance r) async {
      final body = await showDialog<Map<String, Object?>>(
        context: context,
        builder: (_) => _PayoutDialog(rider: r),
      );
      if (body == null || !context.mounted) return;
      try {
        final created = await api.post<Object?>('/admin/rider-pay/${r.userId}/payouts', body: body);
        if (context.mounted) showMessage(context, _outcome(created));
      } on ApiException catch (e) {
        if (context.mounted) showMessage(context, e.message);
      } finally {
        refresh();
      }
    }

    return AdminPage(
      title: 'Rider pay',
      subtitle: 'Riders earn their share of each delivery fee. A payout is sent through the payment provider to the rider\'s saved bank account.',
      child: asyncList<RiderBalance>(
        ref.watch(riderPayProvider),
        retry: refresh,
        empty: 'No rider has earned anything yet',
        data: (list) => ListView.separated(
          padding: const EdgeInsets.fromLTRB(24, 8, 24, 32),
          itemCount: list.length,
          separatorBuilder: (_, _) => const SizedBox(height: 10),
          itemBuilder: (_, i) {
            final r = list[i];
            final owed = r.balanceKobo > 0;
            final who = r.name ?? r.phone ?? 'Rider';
            final initial = r.name != null && r.name!.isNotEmpty ? r.name![0].toUpperCase() : 'R';
            return SurfaceCard(
              key: Key('rider-pay-${r.userId}'),
              padding: const EdgeInsets.all(16),
              child: LayoutBuilder(
                builder: (context, box) {
                  final narrow = box.maxWidth < 560;
                  final identity = Row(
                    children: [
                      Container(
                        width: 44,
                        height: 44,
                        decoration: BoxDecoration(color: owed ? c.primarySoft : c.canvas, borderRadius: BorderRadius.circular(14)),
                        alignment: Alignment.center,
                        child: Text(initial, style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 17)),
                      ),
                      const SizedBox(width: 14),
                      Expanded(
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Text(who, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 16)),
                            if (r.name != null && r.phone != null) Text(r.phone!, style: TextStyle(color: c.muted, fontSize: 13)),
                            const SizedBox(height: 6),
                            Wrap(
                              spacing: 8,
                              runSpacing: 4,
                              children: [
                                _Chip('Earned ${naira(r.earnedKobo)}'),
                                _Chip('Paid ${naira(r.paidKobo)}'),
                                if (r.lastPayoutAt != null) _Chip('Last paid ${watDate(r.lastPayoutAt!)}'),
                              ],
                            ),
                          ],
                        ),
                      ),
                    ],
                  );
                  final money = Column(
                    crossAxisAlignment: narrow ? CrossAxisAlignment.start : CrossAxisAlignment.end,
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      Text(
                        owed ? 'Owed ${naira(r.balanceKobo)}' : 'Settled',
                        style: TextStyle(fontWeight: FontWeight.w700, fontSize: owed ? 20 : 15, color: owed ? c.ink : c.muted),
                      ),
                      if (owed) ...[
                        const SizedBox(height: 8),
                        FilledButton(style: compactButton, onPressed: () => pay(r), child: const Text('Record payout')),
                      ],
                    ],
                  );
                  return narrow
                      ? Column(crossAxisAlignment: CrossAxisAlignment.start, children: [identity, const SizedBox(height: 12), money])
                      : Row(
                          crossAxisAlignment: CrossAxisAlignment.center,
                          children: [
                            Expanded(child: identity),
                            const SizedBox(width: 16),
                            money,
                          ],
                        );
                },
              ),
            );
          },
        ),
      ),
    );
  }
}

class _PayoutDialog extends StatefulWidget {
  const _PayoutDialog({required this.rider});
  final RiderBalance rider;

  @override
  State<_PayoutDialog> createState() => _PayoutDialogState();
}

class _PayoutDialogState extends State<_PayoutDialog> {
  final _form = GlobalKey<FormState>();
  late final _amount = TextEditingController(text: '${widget.rider.balanceKobo / 100}'.replaceAll(RegExp(r'\.0$'), ''));
  final _recipient = TextEditingController();
  final _reference = TextEditingController();
  final _note = TextEditingController();

  @override
  void dispose() {
    _amount.dispose();
    _recipient.dispose();
    _reference.dispose();
    _note.dispose();
    super.dispose();
  }

  void _submit() {
    if (!_form.currentState!.validate()) return;
    final kobo = (double.parse(_amount.text.trim().replaceAll(',', '')) * 100).round();
    Navigator.pop(context, {
      // Leaving out the amount pays whatever is owed at that moment, even if a delivery landed since this page loaded.
      'amountKobo': kobo == widget.rider.balanceKobo ? null : kobo,
      'recipientCode': _recipient.text.trim(),
      'reference': _reference.text.trim(),
      'note': _note.text.trim().isEmpty ? null : _note.text.trim(),
    });
  }

  @override
  Widget build(BuildContext context) {
    final r = widget.rider;
    return AlertDialog(
      title: Text('Pay ${r.name ?? r.phone ?? 'rider'}'),
      content: SizedBox(
        width: 420,
        child: Form(
          key: _form,
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                'Owed ${naira(r.balanceKobo)}. The payment provider sends this. It is marked paid only when it confirms it.',
                style: TextStyle(color: context.colors.muted),
              ),
              const SizedBox(height: 12),
              TextFormField(
                controller: _amount,
                keyboardType: const TextInputType.numberWithOptions(decimal: true),
                decoration: const InputDecoration(labelText: 'Amount sent (₦)'),
                validator: (v) {
                  final n = double.tryParse((v ?? '').trim().replaceAll(',', ''));
                  if (n == null || n <= 0) return 'Enter an amount above zero';
                  return (n * 100).round() > r.balanceKobo ? 'More than the ${naira(r.balanceKobo)} owed' : null;
                },
              ),
              const SizedBox(height: 10),
              TextFormField(
                controller: _recipient,
                decoration: const InputDecoration(labelText: 'Payout recipient', hintText: 'RCP_… (saved when the rider adds their bank)'),
                validator: (v) =>
                    RegExp(r'^RCP_[A-Za-z0-9]+$').hasMatch((v ?? '').trim()) ? null : 'Enter the rider\'s payout recipient code (RCP_…)',
              ),
              const SizedBox(height: 10),
              TextFormField(
                controller: _reference,
                decoration: const InputDecoration(labelText: 'Transfer reference', hintText: 'A unique reference for this transfer'),
                validator: (v) => (v ?? '').trim().length < 3 ? 'At least 3 characters' : null,
              ),
              const SizedBox(height: 10),
              TextFormField(
                controller: _note,
                decoration: const InputDecoration(labelText: 'Note (optional)'),
              ),
            ],
          ),
        ),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('Back')),
        FilledButton(style: compactButton, onPressed: _submit, child: const Text('Record payout')),
      ],
    );
  }
}

String _outcome(Object? created) {
  final status = created is Map && created['status'] is String ? created['status'] as String : null;
  return switch (status) {
    'paid' => 'Paid. The rider is told they were paid.',
    'failed' => 'The payment provider did not send this payout.',
    _ => 'Submitted to the payment provider. The rider is told only after it confirms.',
  };
}

class _Chip extends StatelessWidget {
  const _Chip(this.text);
  final String text;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 4),
      decoration: BoxDecoration(color: c.canvas, borderRadius: BorderRadius.circular(10)),
      child: Text(text, style: TextStyle(fontSize: 12.5, color: c.ink.withValues(alpha: 0.8))),
    );
  }
}
