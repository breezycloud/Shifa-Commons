import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/kora_bar.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/widgets.dart';
import '../partner_models.dart';
import '../partner_providers.dart';
import 'rx_review_screen.dart';

/// Open orders in three lanes: new (accept or reject), in progress (prepare), ready (hand over).
/// Re-read every 15 s so new orders appear without a refresh.
class OrdersBoard extends ConsumerStatefulWidget {
  const OrdersBoard({super.key, required this.pharmacyId});
  final String pharmacyId;

  @override
  ConsumerState<OrdersBoard> createState() => _OrdersBoardState();
}

class _Lane {
  const _Lane(this.title, this.statuses, this.empty, this.svg);
  final String title, empty, svg;
  final Set<String> statuses;
}

const _lanes = [
  _Lane('New', {'placed'}, 'No new orders. New paid orders appear here.', KoraIcons.bell),
  _Lane('In progress', {'accepted', 'preparing'}, 'Nothing being prepared.', KoraIcons.clock),
  _Lane('Ready', {'ready', 'delivery_failed', 'cancelled'}, 'Nothing waiting for pickup.', KoraIcons.bag), // cancelled = only while coming back
];

class _OrdersBoardState extends ConsumerState<OrdersBoard> {
  Timer? _poll;
  int _tab = 0;
  final _busy = <String>{};

  @override
  void initState() {
    super.initState();
    _poll = Timer.periodic(const Duration(seconds: 15), (_) => ref.invalidate(partnerOrdersProvider(widget.pharmacyId)));
  }

  @override
  void dispose() {
    _poll?.cancel();
    super.dispose();
  }

  Future<void> _act(PartnerOrder o, String action, {String? reason, String? pickupCode, required String done}) async {
    setState(() => _busy.add(o.id));
    try {
      await ref.read(apiClientProvider).post<void>('/partner/orders/${o.id}/$action', body: {'reason': reason, 'pickupCode': pickupCode});
      if (mounted) showMessage(context, done);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      ref.invalidate(partnerOrdersProvider(widget.pharmacyId));
      if (mounted) setState(() => _busy.remove(o.id));
    }
  }

  List<Widget> _actions(PartnerOrder o) {
    final busy = _busy.contains(o.id);
    return switch (o.status) {
      'placed' => [
        OutlinedButton(
          onPressed: busy
              ? null
              : () async {
                  final reason = await askText(
                    context,
                    title: 'Reject order ${o.shortRef}?',
                    label: 'Reason the customer will see',
                    maxLength: 300,
                    hint: 'e.g. Out of stock of Amlodipine 5mg',
                    minLength: 5,
                  );
                  if (reason != null) await _act(o, 'reject', reason: reason, done: 'Rejected. The customer is refunded in full.');
                },
          child: const Text('Reject'),
        ),
        FilledButton(
          onPressed: busy ? null : () => _act(o, 'accept', done: 'Accepted ${o.shortRef}'),
          child: const Text('Accept'),
        ),
      ],
      'accepted' => [
        FilledButton(
          onPressed: busy ? null : () => _act(o, 'preparing', done: 'Preparing ${o.shortRef}'),
          child: const Text('Start preparing'),
        ),
      ],
      'preparing' => [
        FilledButton(
          onPressed: busy ? null : () => _act(o, 'ready', done: o.fulfilment == 'delivery' ? 'Ready. A rider is being found.' : 'Ready for pickup'),
          child: const Text('Mark ready'),
        ),
      ],
      _ when o.awaitingReturn => [
        FilledButton.icon(
          onPressed: busy
              ? null
              : () => _act(
                  o,
                  'returned',
                  done: o.status == 'cancelled'
                      ? 'Received. Back in stock.'
                      : o.retryRequested
                      ? 'Received. It goes out to a rider again.'
                      : 'Received. The customer chooses whether to send it again.',
                ),
          icon: KoraIcon(KoraIcons.repeat, size: 18, color: context.colors.onInk),
          label: const Text('Received back'),
        ),
      ],
      'ready' when o.fulfilment == 'pickup' => [
        FilledButton(
          onPressed: busy
              ? null
              : () async {
                  final code = await askText(
                    context,
                    title: 'Hand over ${o.shortRef}',
                    label: 'Pickup code from the customer\'s app',
                    digitsOnly: true,
                    minLength: 4,
                    maxLength: 4,
                  );
                  if (code != null) await _act(o, 'collected', pickupCode: code, done: 'Handed over. Order complete.');
                },
          child: const Text('Hand over'),
        ),
      ],
      _ => const [],
    };
  }

  @override
  Widget build(BuildContext context) {
    final orders = ref.watch(partnerOrdersProvider(widget.pharmacyId));
    return orders.when(
      skipLoadingOnRefresh: true,
      loading: () => const LoadingView(),
      error: (e, _) => MessageView(
        icon: Icons.wifi_off_rounded,
        title: ApiException.from(e).message,
        actionLabel: 'Try again',
        onAction: () => ref.invalidate(partnerOrdersProvider(widget.pharmacyId)),
      ),
      data: (all) {
        List<PartnerOrder> of(_Lane l) => all.where((o) => l.statuses.contains(o.status)).toList();
        final c = context.colors;
        final tones = [c.accentSoft, c.primarySoft, c.lilacSoft];

        Widget lane(_Lane l) {
          final items = of(l);
          return items.isEmpty
              ? Padding(
                  padding: const EdgeInsets.all(28),
                  child: Column(
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      Container(
                        width: 52,
                        height: 52,
                        decoration: BoxDecoration(color: c.surface, shape: BoxShape.circle),
                        child: Center(child: KoraIcon(l.svg, size: 24, color: c.muted)),
                      ),
                      const SizedBox(height: 12),
                      Text(l.empty, style: TextStyle(color: c.muted), textAlign: TextAlign.center),
                    ],
                  ),
                )
              : ListView.separated(
                  padding: const EdgeInsets.fromLTRB(8, 4, 8, 24),
                  itemCount: items.length,
                  separatorBuilder: (_, _) => const SizedBox(height: 10),
                  itemBuilder: (_, i) => _OrderCard(order: items[i], actions: _actions(items[i])),
                );
        }

        Widget header(int i, _Lane l) => Padding(
          padding: const EdgeInsets.fromLTRB(12, 12, 12, 8),
          child: Row(
            children: [
              Container(
                width: 34,
                height: 34,
                decoration: BoxDecoration(color: tones[i], borderRadius: BorderRadius.circular(12)),
                child: Center(child: KoraIcon(l.svg, size: 18, color: contrastInk(tones[i]))),
              ),
              const SizedBox(width: 10),
              Expanded(child: Text(l.title, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w600))),
              Container(
                padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 3),
                decoration: BoxDecoration(color: c.surface, borderRadius: BorderRadius.circular(999)),
                child: Text('${of(l).length}', style: const TextStyle(fontWeight: FontWeight.w700)),
              ),
            ],
          ),
        );

        if (MediaQuery.sizeOf(context).width >= 1000) {
          return Padding(
            padding: const EdgeInsets.fromLTRB(12, 4, 20, 12),
            child: Row(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                for (final (i, l) in _lanes.indexed)
                  Expanded(
                    child: Container(
                      margin: const EdgeInsets.symmetric(horizontal: 4),
                      decoration: BoxDecoration(color: c.line.withValues(alpha: 0.55), borderRadius: BorderRadius.circular(28)),
                      child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [header(i, l), Expanded(child: lane(l))]),
                    ),
                  ),
              ],
            ),
          );
        }
        return Column(
          children: [
            SizedBox(
              height: 48,
              child: ListView(
                scrollDirection: Axis.horizontal,
                padding: const EdgeInsets.symmetric(horizontal: 16),
                children: [
                  for (final (i, l) in _lanes.indexed)
                    Padding(
                      padding: const EdgeInsets.only(right: 8),
                      child: KoraChip(label: '${l.title} · ${of(l).length}', selected: _tab == i, onTap: () => setState(() => _tab = i)),
                    ),
                ],
              ),
            ),
            Expanded(child: lane(_lanes[_tab])),
          ],
        );
      },
    );
  }
}

class _OrderCard extends ConsumerWidget {
  const _OrderCard({required this.order, required this.actions});
  final PartnerOrder order;
  final List<Widget> actions;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final o = order;
    return SurfaceCard(
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Expanded(
                child: Wrap(
                  spacing: 6,
                  runSpacing: 6,
                  crossAxisAlignment: WrapCrossAlignment.center,
                  children: [
                    Text(o.shortRef, style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w700).copyWith(fontFeatures: const [FontFeature.tabularFigures()])),
                    StatusPill(o.fulfilment == 'delivery' ? 'Delivery' : 'Pickup', tone: o.fulfilment == 'delivery' ? Tone.info : Tone.neutral),
                    if (o.needsRx) const StatusPill('Rx', tone: Tone.warn),
                    if (o.awaitingReturn) const StatusPill('Coming back', tone: Tone.bad),
                    if (o.status == 'cancelled') const StatusPill('Cancelled', tone: Tone.bad),
                    if (o.status == 'delivery_failed' && !o.awaitingReturn) const StatusPill('Delivery failed', tone: Tone.warn),
                  ],
                ),
              ),
              const SizedBox(width: 8),
              Text(ago(o.createdAt), style: TextStyle(color: c.muted, fontSize: 12)),
            ],
          ),
          if (o.forLabel != null)
            Padding(
              padding: const EdgeInsets.only(top: 6),
              child: Row(
                children: [
                  KoraIcon(KoraIcons.family, size: 16, color: c.ink),
                  const SizedBox(width: 6),
                  Expanded(
                    child: Text('For ${o.forLabel}', style: const TextStyle(fontWeight: FontWeight.w600)),
                  ),
                ],
              ),
            ),
          const SizedBox(height: 10),
          for (final i in o.items)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 2),
              child: Row(
                children: [
                  SizedBox(
                    width: 36,
                    child: Text('${i.qty}×', style: const TextStyle(fontWeight: FontWeight.w700)),
                  ),
                  Expanded(child: Text(i.productName)),
                  Text(naira(i.unitPriceKobo * i.qty), style: TextStyle(color: c.muted)),
                ],
              ),
            ),
          const Divider(height: 18),
          Row(
            children: [
              Expanded(
                child: Text('Subtotal ${naira(o.subtotalKobo)}', style: const TextStyle(fontWeight: FontWeight.w600)),
              ),
              if (o.prescriptionId != null)
                TextButton.icon(
                  onPressed: () => showPrescriptionFile(context, ref, o.prescriptionId!),
                  icon: KoraIcon(KoraIcons.doc, size: 18, color: c.ink),
                  label: const Text('Prescription'),
                ),
            ],
          ),
          if (o.awaitingReturn || o.status == 'delivery_failed')
            Text(switch (o) {
              _ when o.status == 'cancelled' =>
                'Cancelled after a failed delivery. Tap "Received back" when the rider returns it: it goes back into stock.',
              _ when o.awaitingReturn && o.retryRequested =>
                'The customer wants it sent again. Tap "Received back" when the rider returns it, and it goes out to a new rider.',
              _ when o.awaitingReturn => 'Delivery failed. The rider is bringing it back. Tap "Received back" when you have it.',
              _ => 'Back on your counter. Waiting for the customer to send it again or cancel.',
            }, style: TextStyle(color: c.muted, fontSize: 13)),
          if (o.status == 'ready' && o.fulfilment == 'delivery')
            Text('Waiting for the rider. They confirm pickup in their app.', style: TextStyle(color: c.muted, fontSize: 13)),
          if (actions.isNotEmpty) ...[
            const SizedBox(height: 10),
            Row(
              children: [
                for (final (i, a) in actions.indexed) ...[if (i > 0) const SizedBox(width: 8), Expanded(child: a)],
              ],
            ),
          ],
        ],
      ),
    );
  }
}
