import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/realtime/hub_client.dart';

class OrdersPage {
  const OrdersPage(this.items, this.next);
  final List<OrderSummary> items;
  final String? next;
}

final ordersProvider = FutureProvider.autoDispose<OrdersPage>((ref) async {
  final res = await ref.read(apiClientProvider).get<Map<String, dynamic>>('/orders', query: {'limit': 30});
  return OrdersPage([for (final r in res['items'] as List) OrderSummary.fromJson(r as Json)], res['next'] as String?);
});

final orderProvider = FutureProvider.autoDispose.family<Order, String>(
  (ref, id) async => Order.fromJson(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/orders/$id')),
);

const terminalOrderStatuses = {'completed', 'cancelled', 'expired', 'rejected', 'refunded'};

/// The delivery job for an order; null until the pharmacy has packed it and a job exists.
final trackingProvider = FutureProvider.autoDispose.family<Tracking?, String>((ref, orderId) async {
  try {
    return Tracking.fromJson(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/deliveries/by-order/$orderId'));
  } on ApiException catch (e) {
    if (e.status == 404) return null;
    rethrow;
  }
});

/// Live rider positions while a rider carries the order.
final riderFixProvider = StreamProvider.autoDispose.family<RiderFix, String>(
  (ref, orderId) => ref
      .watch(hubClientProvider)
      .subscribe(hub: '/hubs/tracking', id: orderId, target: 'location')
      .map(RiderFix.fromJson)
      .where((f) => f.orderId == orderId),
);
