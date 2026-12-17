import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:intl/intl.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/widgets.dart';
import 'payment_method_picker.dart';
import 'refill_providers.dart';

class RefillsScreen extends ConsumerWidget {
  const RefillsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final plans = ref.watch(refillPlansProvider);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Refills'),
      body: plans.when(
        skipLoadingOnRefresh: true,
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(refillPlansProvider),
        ),
        data: (list) => list.isEmpty
            ? const MessageView(
                icon: Icons.autorenew_rounded,
                title: 'No refills yet',
                body: 'Open a completed order and choose "Refill automatically" to never run out of regular medicine.',
              )
            : RefreshIndicator(
                onRefresh: () async => ref.invalidate(refillPlansProvider),
                child: Center(
                  child: ConstrainedBox(
                    constraints: const BoxConstraints(maxWidth: 640),
                    child: ListView.separated(
                      padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
                      itemCount: list.length,
                      separatorBuilder: (_, _) => const SizedBox(height: 12),
                      itemBuilder: (_, i) => RefillPlanCard(plan: list[i]),
                    ),
                  ),
                ),
              ),
      ),
    );
  }
}

class RefillPlanCard extends ConsumerStatefulWidget {
  const RefillPlanCard({super.key, required this.plan});
  final RefillPlan plan;

  @override
  ConsumerState<RefillPlanCard> createState() => _RefillPlanCardState();
}

class _RefillPlanCardState extends ConsumerState<RefillPlanCard> {
  bool _busy = false;

  Future<void> _act(Future<void> Function(ApiClient api) action, String done) async {
    setState(() => _busy = true);
    try {
      await action(ref.read(apiClientProvider));
      ref.invalidate(refillPlansProvider);
      if (mounted) showMessage(context, done);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _post(String action, String done) => _act((api) => api.post<void>('/refill-plans/${widget.plan.id}/$action'), done);

  Future<void> _changePayment() async {
    final chosen = await showModalBottomSheet<String>(
      useRootNavigator: true,
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (_) => _ChangePaymentSheet(current: widget.plan.paymentMethodId),
    );
    if (chosen == null || chosen == widget.plan.paymentMethodId && !widget.plan.onHold) return;
    await _act(
      (api) => api.put<void>('/refill-plans/${widget.plan.id}/payment-method', body: {'paymentAuthorizationId': chosen}),
      'Payment method updated',
    );
  }

  Future<void> _cancel() async {
    final sure = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: const Text('Cancel this refill?'),
        content: const Text('No more refills will be charged or sent. You can set it up again from a past order.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Keep it')),
          TextButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Cancel refill')),
        ],
      ),
    );
    if (sure == true) await _post('cancel', 'Refill cancelled');
  }

  void _history() => showModalBottomSheet<void>(
    useRootNavigator: true,
    context: context,
    isScrollControlled: true,
    showDragHandle: true,
    builder: (_) => _HistorySheet(planId: widget.plan.id),
  );

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final p = widget.plan;
    final (label, tone) = p.paused
        ? ('Paused', Tone.neutral)
        : p.onHold
        ? ('Needs you', Tone.warn)
        : ('Active', Tone.good);
    final method = ref.watch(paymentMethodsProvider).value?.where((m) => m.id == p.paymentMethodId).firstOrNull;

    final on = c.onInk;
    final soft = c.onInk.withValues(alpha: 0.7);
    Widget pill(String text, VoidCallback? onTap) => Expanded(
      child: Material(
        color: on.withValues(alpha: 0.14),
        shape: const StadiumBorder(),
        child: InkWell(
          customBorder: const StadiumBorder(),
          onTap: _busy ? null : onTap,
          child: Container(
            height: 44,
            alignment: Alignment.center,
            child: Text(text, style: TextStyle(color: on, fontWeight: FontWeight.w600, fontSize: 14)),
          ),
        ),
      ),
    );

    return SurfaceCard(
      color: c.ink,
      padding: const EdgeInsets.all(20),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(p.items.map((i) => '${i.name} × ${i.qty}').join(', '), style: TextStyle(fontSize: 20, fontWeight: FontWeight.w600, color: on, letterSpacing: -0.3)),
                    const SizedBox(height: 2),
                    Text('${p.pharmacyName} · every ${p.intervalDays} days', style: TextStyle(color: soft, fontSize: 13)),
                  ],
                ),
              ),
              const SizedBox(width: 8),
              StatusPill(label, tone: tone),
              PopupMenuButton<String>(
                enabled: !_busy,
                tooltip: 'Refill options',
                iconColor: on,
                onSelected: (v) => switch (v) {
                  'history' => _history(),
                  _ => _cancel(),
                },
                itemBuilder: (_) => const [
                  PopupMenuItem(value: 'history', child: Text('History')),
                  PopupMenuItem(value: 'cancel', child: Text('Cancel refill')),
                ],
              ),
            ],
          ),
          const SizedBox(height: 16),
          Row(
            children: [
              KoraIcon(KoraIcons.repeat, size: 20, color: soft),
              const SizedBox(width: 10),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(p.paused ? 'Paused' : 'Next refill', style: TextStyle(color: soft, fontSize: 12)),
                    Text(DateFormat('EEE d MMM').format(p.nextRunOn), style: TextStyle(fontWeight: FontWeight.w700, fontSize: 18, color: on)),
                  ],
                ),
              ),
              if (p.lastSubtotalKobo != null)
                Column(
                  crossAxisAlignment: CrossAxisAlignment.end,
                  children: [
                    Text('Last refill', style: TextStyle(color: soft, fontSize: 12)),
                    Text(naira(p.lastSubtotalKobo!), style: TextStyle(fontWeight: FontWeight.w800, fontSize: 18, color: on)),
                  ],
                ),
            ],
          ),
          const SizedBox(height: 10),
          Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Padding(padding: const EdgeInsets.only(top: 2), child: KoraIcon(KoraIcons.check, size: 16, color: c.primary)),
              const SizedBox(width: 8),
              Expanded(
                child: Text(
                  [p.deliveryLine, if (method != null) method.label].join(' · '),
                  style: TextStyle(color: soft, fontSize: 13),
                  maxLines: 2,
                  overflow: TextOverflow.ellipsis,
                ),
              ),
            ],
          ),
          const SizedBox(height: 16),
          Row(
            children: [
              if (!p.paused) ...[pill('Skip', () => _post('skip', 'Next refill skipped')), const SizedBox(width: 8)],
              pill(p.paused ? 'Resume' : 'Pause', () => p.paused ? _post('resume', 'Refill resumed') : _post('pause', 'Refill paused')),
              const SizedBox(width: 8),
              pill('Edit', _changePayment),
            ],
          ),
          if (p.onHold) ...[
            const SizedBox(height: 14),
            _HoldBanner(plan: p, busy: _busy, onResume: () => _post('resume', 'We will try this refill again'), onChangePayment: _changePayment),
          ],
        ],
      ),
    );
  }
}

class _HoldBanner extends StatelessWidget {
  const _HoldBanner({required this.plan, required this.busy, required this.onResume, required this.onChangePayment});
  final RefillPlan plan;
  final bool busy;
  final VoidCallback onResume, onChangePayment;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final (message, fix) = explainHold(plan);
    final (actionLabel, action) = switch (fix) {
      HoldFix.acceptPrice => ('Accept new price', onResume),
      HoldFix.changePayment => ('Change payment method', onChangePayment),
      HoldFix.newPrescription => (
        'Upload prescription',
        () {
          context.push('/prescriptions');
        },
      ),
      HoldFix.retry => ('Try again', onResume),
    };
    return Container(
      padding: const EdgeInsets.all(14),
      decoration: BoxDecoration(color: c.surface, borderRadius: BorderRadius.circular(16)),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Icon(Icons.error_outline_rounded, color: c.warning),
              const SizedBox(width: 10),
              Expanded(child: Text(message, style: TextStyle(color: c.ink))),
            ],
          ),
          if (fix == HoldFix.newPrescription)
            Padding(
              padding: const EdgeInsets.only(top: 6, left: 34),
              child: Text('Once it is approved, set up a new refill from your next order.', style: TextStyle(color: c.muted, fontSize: 13)),
            ),
          const SizedBox(height: 10),
          Align(
            alignment: Alignment.centerRight,
            child: FilledButton.tonal(onPressed: busy ? null : action, child: Text(actionLabel)),
          ),
        ],
      ),
    );
  }
}

class _ChangePaymentSheet extends StatefulWidget {
  const _ChangePaymentSheet({required this.current});
  final String current;

  @override
  State<_ChangePaymentSheet> createState() => _ChangePaymentSheetState();
}

class _ChangePaymentSheetState extends State<_ChangePaymentSheet> {
  late String _selected = widget.current;

  @override
  Widget build(BuildContext context) => SafeArea(
    child: Padding(
      padding: const EdgeInsets.fromLTRB(16, 0, 16, 16),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text('Pay refills with', style: context.text.titleLarge),
          const SizedBox(height: 8),
          Flexible(
            child: SingleChildScrollView(
              child: PaymentMethodPicker(selected: _selected, onChanged: (id) => setState(() => _selected = id)),
            ),
          ),
          const SizedBox(height: 12),
          FilledButton(onPressed: () => Navigator.pop(context, _selected), child: const Text('Use this')),
        ],
      ),
    ),
  );
}

class _HistorySheet extends ConsumerWidget {
  const _HistorySheet({required this.planId});
  final String planId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    return SafeArea(
      child: ConstrainedBox(
        constraints: BoxConstraints(maxHeight: MediaQuery.sizeOf(context).height * 0.7),
        child: ref
            .watch(refillRunsProvider(planId))
            .when(
              loading: () => const LoadingView(),
              error: (e, _) => MessageView(icon: Icons.wifi_off_rounded, title: ApiException.from(e).message),
              data: (runs) => runs.isEmpty
                  ? const MessageView(icon: Icons.history_rounded, title: 'No refills yet', body: 'Each scheduled refill will show here.')
                  : ListView(
                      shrinkWrap: true,
                      padding: const EdgeInsets.fromLTRB(16, 0, 16, 16),
                      children: [
                        Text('History', style: context.text.titleLarge),
                        const SizedBox(height: 8),
                        for (final r in runs)
                          ListTile(
                            contentPadding: EdgeInsets.zero,
                            title: Text(DateFormat('EEE d MMM yyyy').format(r.runOn)),
                            subtitle: r.lastError == null
                                ? (r.attempts > 1 ? Text('${r.attempts} attempts') : null)
                                : Text(r.lastError!, style: TextStyle(color: c.muted)),
                            trailing: StatusPill(humanStatus(r.status), tone: StatusPill.toneFor(r.status)),
                            onTap: r.orderId == null
                                ? null
                                : () {
                                    Navigator.pop(context);
                                    context.go('/orders/${r.orderId}');
                                  },
                          ),
                      ],
                    ),
            ),
      ),
    );
  }
}
