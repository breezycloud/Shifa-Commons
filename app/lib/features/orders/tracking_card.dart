import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_map/flutter_map.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:latlong2/latlong.dart';

import '../../core/api/models.dart';
import '../../core/map_tiles.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'order_providers.dart';

/// Live delivery: map with the pharmacy, the drop-off and the rider, pushed over the tracking hub
/// and re-read from the API every 10 s (the API is the source of truth; pushes only make it smoother).
class TrackingCard extends ConsumerStatefulWidget {
  const TrackingCard({super.key, required this.orderId});
  final String orderId;

  @override
  ConsumerState<TrackingCard> createState() => _TrackingCardState();
}

class _TrackingCardState extends ConsumerState<TrackingCard> {
  Timer? _poll;

  static const _riding = {'assigned', 'picked_up'};

  @override
  void initState() {
    super.initState();
    _poll = Timer.periodic(const Duration(seconds: 10), (_) {
      final status = ref.read(trackingProvider(widget.orderId)).value?.status;
      if (status != 'delivered') ref.invalidate(trackingProvider(widget.orderId));
      if (mounted) setState(() {}); // refresh "updated … ago"
    });
  }

  @override
  void dispose() {
    _poll?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    var t = ref.watch(trackingProvider(widget.orderId)).value;
    if (t != null && _riding.contains(t.status)) {
      final fix = ref.watch(riderFixProvider(widget.orderId)).value;
      if (fix != null && (t.riderSeenAt == null || fix.at.isAfter(t.riderSeenAt!))) t = t.withRider(fix.lat, fix.lng, fix.at);
    }

    final (title, body) = switch (t?.status) {
      // 'failed' while the order is ready again = sent again after a failed delivery, moments before the job reopens.
      null || 'pending' || 'failed' => ('Finding a rider', 'We are matching your order with a rider near the pharmacy.'),
      'assigned' => ('Rider heading to the pharmacy', 'Your order is packed and waiting for pickup.'),
      'picked_up' => ('On the way to you', 'Keep your delivery code ready for the rider.'),
      'delivered' => ('Delivered', 'The rider confirmed the handover.'),
      _ => ('Delivery stopped', 'Our team will contact you about this delivery.'),
    };

    return SurfaceCard(
      padding: EdgeInsets.zero,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          if (t != null) SizedBox(height: 220, child: _Map(tracking: t)),
          Padding(
            padding: const EdgeInsets.all(18),
            child: Row(
              children: [
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(title, style: context.text.titleMedium),
                      const SizedBox(height: 2),
                      Text(body, style: TextStyle(color: c.muted, fontSize: 13)),
                    ],
                  ),
                ),
                if (t != null && t.hasRider && _riding.contains(t.status)) ...[const SizedBox(width: 12), _RiderDistance(tracking: t)],
              ],
            ),
          ),
        ],
      ),
    );
  }
}

class _RiderDistance extends StatelessWidget {
  const _RiderDistance({required this.tracking});
  final Tracking tracking;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final t = tracking;
    final target = t.status == 'picked_up' ? LatLng(t.dropoffLat, t.dropoffLng) : LatLng(t.pickupLat, t.pickupLng);
    final km = const Distance().as(LengthUnit.Meter, LatLng(t.riderLat!, t.riderLng!), target) / 1000;
    final age = t.riderSeenAt == null ? null : DateTime.now().difference(t.riderSeenAt!);
    final live = age != null && age.inSeconds < 60;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.end,
      children: [
        Text(km < 1 ? '${(km * 1000).round()} m' : '${km.toStringAsFixed(1)} km', style: context.text.titleLarge),
        Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            if (live) ...[
              Container(
                width: 8,
                height: 8,
                decoration: BoxDecoration(color: c.success, shape: BoxShape.circle),
              ),
              const SizedBox(width: 4),
            ],
            Text(
              live ? 'Live' : (age == null ? 'No signal yet' : 'Seen ${age.inMinutes} min ago'),
              style: TextStyle(color: live ? c.success : c.muted, fontSize: 12, fontWeight: FontWeight.w600),
            ),
          ],
        ),
      ],
    );
  }
}

class _Map extends ConsumerWidget {
  const _Map({required this.tracking});
  final Tracking tracking;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final t = tracking;
    final pickup = LatLng(t.pickupLat, t.pickupLng);
    final dropoff = LatLng(t.dropoffLat, t.dropoffLng);
    final rider = t.hasRider ? LatLng(t.riderLat!, t.riderLng!) : null;
    final target = t.status == 'picked_up' ? dropoff : pickup;

    Marker pin(LatLng at, IconData icon, Color bg, Color fg, String label) => Marker(
      point: at,
      width: 40,
      height: 40,
      child: Semantics(
        label: label,
        child: Container(
          decoration: BoxDecoration(
            color: bg,
            shape: BoxShape.circle,
            border: Border.all(color: Colors.white, width: 2),
            boxShadow: [BoxShadow(color: Colors.black.withValues(alpha: 0.2), blurRadius: 6)],
          ),
          child: Icon(icon, size: 20, color: fg),
        ),
      ),
    );

    return FlutterMap(
      // Refit when the leg changes (to the pharmacy, then to the customer).
      key: ValueKey(t.status),
      options: MapOptions(
        initialCameraFit: CameraFit.bounds(
          bounds: LatLngBounds.fromPoints([pickup, dropoff, ?rider]),
          padding: const EdgeInsets.all(48),
          maxZoom: 16,
        ),
        interactionOptions: const InteractionOptions(flags: InteractiveFlag.all & ~InteractiveFlag.rotate),
      ),
      children: [
        ...baseMapLayers(ref, userAgent: 'com.healthmarket.app').take(1),
        if (rider != null && t.status != 'delivered')
          PolylineLayer(
            polylines: [
              Polyline(
                points: [rider, target],
                strokeWidth: 4,
                color: c.ink,
                pattern: StrokePattern.dashed(segments: const [10, 8]),
              ),
            ],
          ),
        MarkerLayer(
          markers: [
            pin(pickup, Icons.local_pharmacy_rounded, c.primary, contrastInk(c.primary), 'Pharmacy'),
            pin(dropoff, Icons.home_rounded, c.surface, c.ink, 'Your address'),
            if (rider != null) pin(rider, Icons.delivery_dining_rounded, c.ink, c.onInk, 'Rider'),
          ],
        ),
        ...baseMapLayers(ref, userAgent: 'com.healthmarket.app').skip(1),
      ],
    );
  }
}

/// Order statuses during which the delivery map is worth showing.
const trackableOrderStatuses = {'ready', 'out_for_delivery'};

/// Small helper so the order screen reads naturally.
Widget? trackingFor(Order o) => o.fulfilment == 'delivery' && trackableOrderStatuses.contains(o.status) ? TrackingCard(orderId: o.id) : null;
