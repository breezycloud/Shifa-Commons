import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../admin_providers.dart';
import '../row_card.dart';
import '../admin_shell.dart';
import '../../core/widgets/actions.dart';

/// Find an order by the reference a customer reads out (#9EC089) or their phone number.
class SupportScreen extends ConsumerStatefulWidget {
  const SupportScreen({super.key});

  @override
  ConsumerState<SupportScreen> createState() => _SupportScreenState();
}

class _SupportScreenState extends ConsumerState<SupportScreen> {
  final _q = TextEditingController();
  String _query = '';

  @override
  void dispose() {
    _q.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return AdminPage(
      title: 'Support',
      subtitle: 'Look up an order to see everything that happened to it',
      child: Column(
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(24, 4, 24, 12),
            child: TextField(
              controller: _q,
              autofocus: true,
              textInputAction: TextInputAction.search,
              decoration: const InputDecoration(prefixIcon: Icon(Icons.search_rounded), hintText: 'Order reference (#9EC089) or customer phone'),
              onSubmitted: (v) => setState(() => _query = v),
            ),
          ),
          Expanded(
            child: _query.trim().isEmpty
                ? const MessageView(
                    icon: Icons.support_agent_outlined,
                    title: 'Search to start',
                    body: 'Customers see the reference on their order screen and in texts.',
                  )
                : ref
                      .watch(orderSearchProvider(_query))
                      .when(
                        loading: () => const LoadingView(),
                        error: (e, _) => MessageView(icon: Icons.info_outline_rounded, title: ApiException.from(e).message),
                        data: (hits) => hits.isEmpty
                            ? const MessageView(icon: Icons.search_off_rounded, title: 'No orders found')
                            : ListView.separated(
                                padding: const EdgeInsets.fromLTRB(24, 0, 24, 24),
                                itemCount: hits.length,
                                separatorBuilder: (_, _) => const SizedBox(height: 8),
                                itemBuilder: (_, i) {
                                  final h = hits[i];
                                  return RowCard(
                                    title: Text('${h.reference} · ${h.pharmacyName}'),
                                    subtitle: Text(
                                      [
                                        h.customerName ?? 'No name',
                                        h.customerPhone ?? '',
                                        watDateTime(h.createdAt),
                                        naira(h.totalKobo),
                                      ].where((s) => s.isNotEmpty).join(' · '),
                                    ),
                                    trailing: StatusPill(humanStatus(h.status), tone: StatusPill.toneFor(h.status)),
                                    onTap: () => context.go('/support/${h.id}'),
                                  );
                                },
                              ),
                      ),
          ),
        ],
      ),
    );
  }
}

/// One order across modules: who, what, when, where it is, and the money.
class AdminOrderScreen extends ConsumerWidget {
  const AdminOrderScreen({super.key, required this.orderId});
  final String orderId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    return ref
        .watch(adminOrderProvider(orderId))
        .when(
          loading: () => const LoadingView(),
          error: (e, _) => MessageView(
            icon: Icons.wifi_off_rounded,
            title: ApiException.from(e).message,
            actionLabel: 'Try again',
            onAction: () => ref.invalidate(adminOrderProvider(orderId)),
          ),
          data: (o) {
            final h = o.head;
            final d = o.delivery;
            final dispute = o.dispute;
            String? when(Object? v) => v == null ? null : watDateTime(DateTime.parse(v as String));
            Widget card(String title, List<Widget> children) => Padding(
              padding: const EdgeInsets.only(bottom: 16),
              child: SurfaceCard(
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [SectionHeader(title), ...children]),
              ),
            );
            return AdminPage(
              title: 'Order ${h['reference']}',
              showTitle: true,
              actions: [
                StatusPill(humanStatus(o.status), tone: StatusPill.toneFor(o.status)),
                const SizedBox(width: 8),
                IconButton(tooltip: 'Refresh', onPressed: () => ref.invalidate(adminOrderProvider(orderId)), icon: const Icon(Icons.refresh_rounded)),
                TextButton(onPressed: () => context.go('/support'), child: const Text('Back to search')),
              ],
              child: ListView(
                padding: const EdgeInsets.fromLTRB(24, 8, 24, 32),
                children: [
                  // Side by side on a wide screen, one under the other on a narrow one, always the full width.
                  LayoutBuilder(
                    builder: (context, box) {
                      final customer = card('Customer and pharmacy', [
                        Fact('Customer', h['customerName'] as String?),
                        Fact('Customer phone', h['customerPhone'] as String?),
                        Fact('Pharmacy', h['pharmacyName'] as String),
                        Fact('Pharmacy phone', h['pharmacyPhone'] as String),
                        Fact('Fulfilment', h['fulfilment'] == 'delivery' ? 'Delivery to ${h['deliveryLine'] ?? '—'}' : 'Pickup at the pharmacy'),
                        Fact('Created', when(h['createdAt'])),
                        if (h['awaitingReturn'] == true) const Fact('Package', 'On its way back to the pharmacy'),
                        if (h['retryRequested'] == true) const Fact('Customer asked', 'Send it again once it is back'),
                      ]);
                      final money = card('Items and money', [
                        for (final i in o.list('items'))
                          Fact(
                            '${i['qty']} × ${i['productName']}${i['rxRequired'] == true ? ' (Rx)' : ''}',
                            naira((i['unitPriceKobo'] as num).toInt() * (i['qty'] as num).toInt()),
                          ),
                        const Divider(),
                        Fact('Subtotal', naira((h['subtotalKobo'] as num).toInt())),
                        Fact('Delivery', naira((h['deliveryKobo'] as num).toInt())),
                        Fact('Service fee', naira((h['serviceFeeKobo'] as num).toInt())),
                        Fact('Total', naira((h['totalKobo'] as num).toInt())),
                      ]);
                      return box.maxWidth >= 1000
                          ? Row(
                              crossAxisAlignment: CrossAxisAlignment.start,
                              children: [
                                Expanded(child: customer),
                                const SizedBox(width: 16),
                                Expanded(child: money),
                              ],
                            )
                          : Column(children: [customer, money]);
                    },
                  ),
                  card('Timeline', [
                    for (final s in o.list('history'))
                      ListTile(
                        contentPadding: EdgeInsets.zero,
                        dense: true,
                        leading: Icon(Icons.circle, size: 10, color: c.primary),
                        title: Text(s['fromStatus'] == s['toStatus'] ? 'Update' : humanStatus(s['toStatus'] as String)),
                        subtitle: Text([if (s['note'] != null) s['note'] as String, 'by ${s['actorName'] ?? 'the system'}'].join(' · ')),
                        trailing: Text(when(s['at']) ?? '', style: TextStyle(color: c.muted, fontSize: 12)),
                      ),
                  ]),
                  if (d != null)
                    card('Delivery', [
                      Fact('Status', humanStatus(d['status'] as String)),
                      Fact('Rider', [d['riderName'], d['riderPhone']].whereType<String>().join(' · ')),
                      Fact('Assigned', when(d['assignedAt'])),
                      Fact('Picked up', when(d['pickedUpAt'])),
                      Fact('Delivered', when(d['deliveredAt'])),
                      if (d['failedReason'] != null) ...[
                        // A job that was sent again keeps its last failure for reference.
                        Fact(d['status'] == 'failed' ? 'Failed because' : 'Earlier attempt failed', humanStatus(d['failedReason'] as String)),
                        Fact('Rider note', d['failedNote'] as String?),
                        Fact('Reported from', d['failedDistanceM'] == null ? null : '${d['failedDistanceM']} m from the address'),
                        Fact('Back at pharmacy', when(h['returnedAt']) ?? (h['awaitingReturn'] == true ? 'Not yet' : null)),
                      ],
                    ]),
                  card('Payments and refunds', [
                    for (final p in o.list('payments'))
                      Fact(
                        'Payment',
                        '${humanStatus(p['status'] as String)} · ${naira((p['amountKobo'] as num).toInt())} · ${when(p['paidAt']) ?? 'not paid'} · ${p['reference']}',
                      ),
                    for (final r in o.list('refunds'))
                      Fact(
                        'Refund',
                        '${humanStatus(r['status'] as String)} · ${naira((r['amountKobo'] as num).toInt())} · ${r['reason']}${r['lastError'] == null ? '' : ' · ${r['lastError']}'}',
                      ),
                    if (o.list('payments').isEmpty && o.list('refunds').isEmpty) const Fact('Payments', 'None'),
                  ]),
                  if (dispute != null)
                    card('Dispute', [
                      Fact('Customer said', dispute['reason'] as String),
                      Fact('Raised', when(dispute['createdAt'])),
                      Fact('Resolution', dispute['resolution'] == null ? 'Open' : humanStatus(dispute['resolution'] as String)),
                      Fact('Note', dispute['note'] as String?),
                    ]),
                ],
              ),
            );
          },
        );
  }
}

/// Small helper for screens that link to an order from other lists.
void openOrder(BuildContext context, String orderId) => context.go('/support/$orderId');
