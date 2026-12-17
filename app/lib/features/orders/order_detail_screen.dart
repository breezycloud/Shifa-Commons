import '../../core/widgets/kora_bar.dart';
import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/payments.dart';
import '../../core/polling.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../checkout/address_sheet.dart';
import '../refills/refill_setup_screen.dart';
import 'order_providers.dart';
import 'tracking_card.dart';

class OrderDetailScreen extends ConsumerStatefulWidget {
  const OrderDetailScreen({super.key, required this.orderId});
  final String orderId;

  @override
  ConsumerState<OrderDetailScreen> createState() => _OrderDetailScreenState();
}

class _OrderDetailScreenState extends ConsumerState<OrderDetailScreen> {
  Timer? _poll;
  final _payKey = ApiClient.newIdempotencyKey();
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    // Live status while the order is moving (also catches the payment confirmation after checkout).
    _poll = pollStatus(
      status: () => ref.read(orderProvider(widget.orderId)).value?.status,
      moving: (s) => !terminalOrderStatuses.contains(s),
      refresh: () => ref.invalidate(orderProvider(widget.orderId)),
      every: const Duration(seconds: 10),
    );
  }

  @override
  void dispose() {
    _poll?.cancel();
    super.dispose();
  }

  Future<void> _act(Future<void> Function(ApiClient api) action, String done) async {
    setState(() => _busy = true);
    try {
      await action(ref.read(apiClientProvider));
      ref.invalidate(orderProvider(widget.orderId));
      ref.invalidate(ordersProvider);
      if (mounted) showMessage(context, done);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  /// Same address, or a corrected one (after "wrong address"); no extra delivery fee.
  Future<void> _retry(Order o) async {
    final choice = await showModalBottomSheet<_RetryChoice>(
      useRootNavigator: true,
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (_) => _RetrySheet(current: o.deliveryLine),
    );
    if (choice == null) return;
    setState(() => _busy = true);
    try {
      final res = await ref
          .read(apiClientProvider)
          .post<Map<String, dynamic>>('/orders/${o.id}/retry-delivery', body: {'deliveryAddress': choice.address?.toDelivery()});
      if (mounted) {
        showMessage(
          context,
          res['waitingForReturn'] == true
              ? 'We will send it again as soon as it is back at ${o.pharmacyName}.'
              : 'Sending it again. We will tell you when a rider has it.',
        );
      }
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      ref.invalidate(orderProvider(widget.orderId));
      ref.invalidate(ordersProvider);
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<int?> _askStars() => showDialog<int>(
    context: context,
    builder: (ctx) => SimpleDialog(
      title: const Text('Rate this pharmacy'),
      children: [
        for (var s = 5; s >= 1; s--)
          SimpleDialogOption(
            onPressed: () => Navigator.pop(ctx, s),
            child: Text('${'★' * s}${'☆' * (5 - s)}', style: const TextStyle(fontSize: 22)),
          ),
      ],
    ),
  );

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final order = ref.watch(orderProvider(widget.orderId));
    return Scaffold(
      appBar: const KoraAppBar(title: 'Order'),
      body: order.when(
        skipLoadingOnRefresh: true,
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(orderProvider(widget.orderId)),
        ),
        data: (o) => Center(
          child: ConstrainedBox(
            constraints: const BoxConstraints(maxWidth: 640),
            child: ListView(
              padding: EdgeInsets.fromLTRB(16, 8, 16, 24 + MediaQuery.paddingOf(context).bottom),
              children: [
                SurfaceCard(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Row(
                        children: [
                          Expanded(child: Text(o.pharmacyName, style: const TextStyle(fontSize: 19, fontWeight: FontWeight.w600))),
                          StatusPill(humanStatus(o.status), tone: StatusPill.toneFor(o.status)),
                        ],
                      ),
                      if (o.forLabel != null)
                        Padding(
                          padding: const EdgeInsets.only(top: 4),
                          child: Text('For ${o.forLabel}', style: const TextStyle(fontWeight: FontWeight.w600)),
                        ),
                      const SizedBox(height: 4),
                      Text(
                        'Order ${orderRef(o.id)} · ${o.fulfilment == 'delivery' ? 'Delivery to ${o.deliveryLine ?? 'your address'}' : 'Pick up at the pharmacy'} · ${watDateTime(o.createdAt)}',
                        style: TextStyle(color: c.muted, fontSize: 13),
                      ),
                    ],
                  ),
                ),
                if (o.status == 'delivery_failed') ...[const SizedBox(height: 12), _FailedDelivery(order: o)],
                if (!terminalOrderStatuses.contains(o.status) &&
                    o.status != 'pending_payment' &&
                    o.status != 'delivered' &&
                    o.status != 'delivery_failed') ...[
                  const SizedBox(height: 12),
                  SurfaceCard(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(o.fulfilment == 'delivery' ? 'Delivery code' : 'Pickup code', style: const TextStyle(fontWeight: FontWeight.w600)),
                        Text(
                          o.fulfilment == 'delivery' ? 'Read it to the rider at your door. Do not share it before.' : 'Show it at the counter.',
                          style: TextStyle(color: c.muted, fontSize: 13),
                        ),
                        const SizedBox(height: 10),
                        Row(
                          children: [
                            for (final d in o.handoverCode.split(''))
                              Container(
                                margin: const EdgeInsets.only(right: 6),
                                width: 44,
                                height: 52,
                                alignment: Alignment.center,
                                decoration: BoxDecoration(color: c.canvas, borderRadius: BorderRadius.circular(14)),
                                child: Text(d, style: const TextStyle(fontSize: 22, fontWeight: FontWeight.w800)),
                              ),
                          ],
                        ),
                      ],
                    ),
                  ),
                ],
                if (trackingFor(o) case final tracking?) ...[const SizedBox(height: 12), tracking],
                const SizedBox(height: 12),
                SurfaceCard(
                  child: Column(
                    children: [
                      for (final i in o.items) _Line('${i.productName} × ${i.qty}', naira(i.unitPriceKobo * i.qty)),
                      const Divider(height: 20),
                      _Line('Subtotal', naira(o.subtotalKobo)),
                      if (o.deliveryKobo > 0) _Line('Delivery', naira(o.deliveryKobo)),
                      _Line('Service fee', naira(o.serviceFeeKobo)),
                      _Line('Total', naira(o.totalKobo), strong: true),
                    ],
                  ),
                ),
                const SizedBox(height: 12),
                SurfaceCard(
                  child: Column(
                    children: [
                      for (final (i, step) in o.history.indexed)
                        _Step(
                          // Same status twice = a note on it (e.g. "you asked us to deliver again"), not a new stage.
                          label: step.fromStatus == step.toStatus ? 'Update' : humanStatus(step.toStatus),
                          time: watDateTime(step.at),
                          note: step.note,
                          current: i == o.history.length - 1,
                          last: i == o.history.length - 1,
                        ),
                    ],
                  ),
                ),
                const SizedBox(height: 16),
                ..._actions(o),
              ],
            ),
          ),
        ),
      ),
    );
  }

  List<Widget> _actions(Order o) {
    final gap = const SizedBox(height: 10);
    return switch (o.status) {
      'pending_payment' => [
        FilledButton.icon(
          onPressed: _busy ? null : () => _act((_) => startPayment(context, ref, '/orders/${o.id}/pay', idempotencyKey: _payKey), 'Payment started'),
          icon: const Icon(Icons.lock_outline_rounded),
          label: Text('Pay ${naira(o.totalKobo)}'),
        ),
        gap,
        OutlinedButton(
          onPressed: _busy
              ? null
              : () => _act((api) => api.post<void>('/orders/${o.id}/cancel', body: {'reason': 'Changed my mind'}), 'Order cancelled'),
          child: const Text('Cancel order'),
        ),
      ],
      'placed' => [
        OutlinedButton(
          onPressed: _busy
              ? null
              : () => _act(
                  (api) => api.post<void>('/orders/${o.id}/cancel', body: {'reason': 'Cancelled by customer'}),
                  'Cancelled. Your refund is on its way.',
                ),
          child: const Text('Cancel and get a refund'),
        ),
      ],
      'delivery_failed' => [
        if (!o.retryRequested) ...[
          FilledButton.icon(icon: const Icon(Icons.replay_rounded), label: const Text('Deliver again'), onPressed: _busy ? null : () => _retry(o)),
          gap,
        ],
        OutlinedButton(
          onPressed: _busy
              ? null
              : () async {
                  final sure = await showDialog<bool>(
                    context: context,
                    builder: (ctx) => AlertDialog(
                      title: const Text('Cancel this order?'),
                      content: Text('You get ${naira(o.totalKobo)} back in full, delivery fee included.'),
                      actions: [
                        TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Keep it')),
                        TextButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Cancel order')),
                      ],
                    ),
                  );
                  if (sure != true) return;
                  await _act(
                    (api) => api.post<void>('/orders/${o.id}/cancel', body: {'reason': 'Cancelled after a failed delivery'}),
                    'Cancelled. Your full refund is on its way.',
                  );
                },
          child: const Text('Cancel for a full refund'),
        ),
      ],
      'delivered' => [
        FilledButton(
          onPressed: _busy ? null : () => _act((api) => api.post<void>('/orders/${o.id}/confirm-received'), 'Thanks for confirming'),
          child: const Text('I received everything'),
        ),
        gap,
        OutlinedButton(
          onPressed: _busy
              ? null
              : () async {
                  final reason = await askText(
                    context,
                    title: 'Report a problem',
                    hint: 'What was wrong? e.g. wrong item, damaged pack',
                    confirm: 'Send',
                    minLength: 5,
                    maxLines: 3,
                  );
                  if (reason == null) return;
                  await _act((api) => api.post<void>('/orders/${o.id}/dispute', body: {'reason': reason}), 'Reported. Our team will contact you.');
                },
          child: const Text('Report a problem'),
        ),
      ],
      'completed' => [
        if (o.fulfilment == 'delivery') ...[
          FilledButton.icon(
            icon: const Icon(Icons.autorenew_rounded),
            label: const Text('Refill automatically'),
            onPressed: () => context.push('/refills/new', extra: RefillSetupArgs.fromOrder(o)),
          ),
          gap,
        ],
        OutlinedButton.icon(
          icon: const Icon(Icons.star_outline_rounded),
          label: const Text('Rate the pharmacy'),
          onPressed: _busy
              ? null
              : () async {
                  final stars = await _askStars();
                  if (stars != null) {
                    await _act((api) => api.post<void>('/orders/${o.id}/rating', body: {'stars': stars, 'comment': null}), 'Thanks for rating');
                  }
                },
        ),
      ],
      _ => const [],
    };
  }
}

class _Line extends StatelessWidget {
  const _Line(this.label, this.value, {this.strong = false});
  final String label, value;
  final bool strong;

  @override
  Widget build(BuildContext context) {
    final style = TextStyle(fontWeight: strong ? FontWeight.w800 : FontWeight.w400, fontSize: strong ? 18 : 14);
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 3),
      child: Row(
        children: [
          Expanded(child: Text(label, style: style)),
          Text(value, style: style),
        ],
      ),
    );
  }
}

class _Step extends StatelessWidget {
  const _Step({required this.label, required this.time, required this.current, required this.last, this.note});
  final String label, time;
  final String? note;
  final bool current, last;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return IntrinsicHeight(
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          SizedBox(
            width: 22,
            child: Column(
              children: [
                const SizedBox(height: 4),
                Container(
                  width: 14,
                  height: 14,
                  decoration: BoxDecoration(
                    shape: BoxShape.circle,
                    color: current ? c.surface : c.primary,
                    border: Border.all(color: current ? c.ink : c.primary, width: current ? 4 : 0),
                  ),
                ),
                if (!last) Expanded(child: Container(width: 2, color: c.line)),
              ],
            ),
          ),
          const SizedBox(width: 10),
          Expanded(
            child: Padding(
              padding: const EdgeInsets.only(bottom: 14),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(label, style: TextStyle(fontWeight: current ? FontWeight.w700 : FontWeight.w500, fontSize: 15)),
                  Text(time, style: TextStyle(color: c.muted, fontSize: 12.5)),
                  if (note != null && note!.isNotEmpty) Text(note!, style: TextStyle(color: c.muted, fontSize: 13)),
                ],
              ),
            ),
          ),
        ],
      ),
    );
  }
}

class _FailedDelivery extends StatelessWidget {
  const _FailedDelivery({required this.order});
  final Order order;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    // The rider's report, not the later "you asked us to deliver again" entry.
    final why = order.history.where((h) => h.fromStatus == 'out_for_delivery' && h.toStatus == 'delivery_failed').lastOrNull?.note;
    return Container(
      padding: const EdgeInsets.all(16),
      decoration: BoxDecoration(color: c.warning.withValues(alpha: 0.12), borderRadius: BorderRadius.circular(Radii.card)),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Icon(Icons.info_outline_rounded, color: c.warning),
          const SizedBox(width: 12),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text('We could not deliver this order', style: context.text.titleMedium),
                if (why != null) Padding(padding: const EdgeInsets.only(top: 4), child: Text(why)),
                const SizedBox(height: 6),
                Text(
                  order.retryRequested
                      ? 'You asked us to send it again. It goes out as soon as ${order.pharmacyName} has it back, at no extra cost.'
                      : '${order.awaitingReturn ? 'The rider is taking it back to ${order.pharmacyName}. ' : ''}Send it again at no extra cost, or cancel for a full refund.',
                  style: TextStyle(color: c.muted, fontSize: 13),
                ),
                if (order.replyBy != null)
                  Padding(
                    padding: const EdgeInsets.only(top: 6),
                    child: Text(
                      'Choose by ${watDateTime(order.replyBy!)}. After that we cancel it and refund you in full.',
                      style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 13),
                    ),
                  ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

class _RetryChoice {
  const _RetryChoice(this.address);
  final Address? address; // null = same address as before
}

class _RetrySheet extends ConsumerStatefulWidget {
  const _RetrySheet({this.current});
  final String? current;

  @override
  ConsumerState<_RetrySheet> createState() => _RetrySheetState();
}

class _RetrySheetState extends ConsumerState<_RetrySheet> {
  String _choice = 'same';

  @override
  Widget build(BuildContext context) {
    final addresses = ref.watch(addressesProvider).value ?? const <Address>[];
    return SafeArea(
      child: Padding(
        padding: const EdgeInsets.fromLTRB(16, 0, 16, 16),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Text('Deliver again to', style: context.text.titleLarge),
            const SizedBox(height: 8),
            RadioGroup<String>(
              groupValue: _choice,
              onChanged: (v) => setState(() => _choice = v ?? _choice),
              child: Column(
                children: [
                  RadioListTile<String>(
                    value: 'same',
                    title: const Text('The same address'),
                    subtitle: widget.current == null ? null : Text(widget.current!),
                  ),
                  for (final a in addresses)
                    if (a.line1 != widget.current)
                      RadioListTile<String>(
                        value: a.id,
                        title: Text(a.label),
                        subtitle: Text([a.line1, if (a.landmark != null) a.landmark].join(' · ')),
                      ),
                ],
              ),
            ),
            Align(
              alignment: Alignment.centerLeft,
              child: TextButton.icon(
                icon: const Icon(Icons.add_location_alt_outlined),
                label: const Text('Add a new address'),
                onPressed: () async {
                  final added = await showAddAddressSheet(context);
                  if (added != null) setState(() => _choice = added.id);
                },
              ),
            ),
            const SizedBox(height: 8),
            FilledButton(
              onPressed: () => Navigator.pop(context, _RetryChoice(_choice == 'same' ? null : addresses.where((a) => a.id == _choice).firstOrNull)),
              child: const Text('Send it again'),
            ),
          ],
        ),
      ),
    );
  }
}
