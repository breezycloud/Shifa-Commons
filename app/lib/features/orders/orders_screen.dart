import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/product_art.dart';
import '../../core/widgets/widgets.dart';
import 'order_providers.dart';

class OrdersScreen extends ConsumerStatefulWidget {
  const OrdersScreen({super.key});

  @override
  ConsumerState<OrdersScreen> createState() => _OrdersScreenState();
}

class _OrdersScreenState extends ConsumerState<OrdersScreen> {
  final _more = <OrderSummary>[];
  String? _cursor;
  bool _loadingMore = false;

  Future<void> _loadMore(String cursor) async {
    setState(() => _loadingMore = true);
    try {
      final res = await ref.read(apiClientProvider).get<Map<String, dynamic>>('/orders', query: {'limit': 30, 'cursor': cursor});
      setState(() {
        _more.addAll([for (final r in res['items'] as List) OrderSummary.fromJson(r as Json)]);
        _cursor = res['next'] as String?;
      });
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _loadingMore = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final page = ref.watch(ordersProvider);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Orders', showBack: false),
      body: page.when(
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(ordersProvider),
        ),
        data: (first) {
          final items = [...first.items, ..._more];
          final next = _more.isEmpty ? first.next : _cursor;
          if (items.isEmpty) {
            return MessageView(
              icon: Icons.receipt_long_outlined,
              title: 'No orders yet',
              body: 'Medicines you order appear here.',
              actionLabel: 'Find medicines',
              onAction: () => context.push('/search'),
            );
          }
          return RefreshIndicator(
            onRefresh: () async {
              setState(() {
                _more.clear();
                _cursor = null;
              });
              ref.invalidate(ordersProvider);
              await ref.read(ordersProvider.future);
            },
            child: ListView.separated(
              padding: EdgeInsets.fromLTRB(16, 8, 16, 24 + MediaQuery.paddingOf(context).bottom),
              itemCount: items.length + (next != null ? 1 : 0),
              separatorBuilder: (_, _) => const SizedBox(height: 10),
              itemBuilder: (context, i) {
                if (i == items.length) {
                  return OutlinedButton(
                    onPressed: _loadingMore ? null : () => _loadMore(next!),
                    child: Text(_loadingMore ? 'Loading…' : 'Load more'),
                  );
                }
                final o = items[i];
                final active = !terminalOrderStatuses.contains(o.status);
                final stage = switch (o.status) {
                  'placed' || 'pending_payment' => 1,
                  'accepted' => 2,
                  'preparing' || 'ready' => 3,
                  'out_for_delivery' => 4,
                  _ => 5,
                };
                return SurfaceCard(
                  onTap: () => context.push('/orders/${o.id}'),
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Row(
                        children: [
                          Container(
                            width: 48,
                            height: 48,
                            alignment: Alignment.center,
                            decoration: BoxDecoration(color: ProductTone.of(o.id).soft, borderRadius: BorderRadius.circular(16)),
                            child: Text(o.pharmacyName[0], style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 18)),
                          ),
                          const SizedBox(width: 12),
                          Expanded(
                            child: Column(
                              crossAxisAlignment: CrossAxisAlignment.start,
                              children: [
                                Text(o.pharmacyName, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 16)),
                                Text(
                                  '${o.itemCount} item${o.itemCount == 1 ? '' : 's'} · ${watDateTime(o.createdAt)}',
                                  style: TextStyle(color: c.muted, fontSize: 13),
                                ),
                              ],
                            ),
                          ),
                          const SizedBox(width: 8),
                          Column(
                            crossAxisAlignment: CrossAxisAlignment.end,
                            children: [
                              Text(naira(o.totalKobo), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
                              const SizedBox(height: 4),
                              StatusPill(humanStatus(o.status), tone: StatusPill.toneFor(o.status)),
                            ],
                          ),
                        ],
                      ),
                      if (active) ...[
                        const SizedBox(height: 14),
                        Row(
                          children: [
                            for (var n = 1; n <= 5; n++)
                              Expanded(
                                child: Container(
                                  height: 6,
                                  margin: EdgeInsets.only(right: n == 5 ? 0 : 6),
                                  decoration: BoxDecoration(color: n <= stage ? c.primary : c.line, borderRadius: BorderRadius.circular(3)),
                                ),
                              ),
                          ],
                        ),
                      ],
                    ],
                  ),
                );
              },
            ),
          );
        },
      ),
    );
  }
}
