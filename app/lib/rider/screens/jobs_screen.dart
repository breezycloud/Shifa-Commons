import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_map/flutter_map.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:latlong2/latlong.dart';
import 'package:url_launcher/url_launcher.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/map_tiles.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../rider_location.dart';
import '../rider_models.dart';
import '../rider_onboarding.dart';
import '../rider_providers.dart';
import 'fail_sheet.dart';

/// The rider's main screen: go online, carry the current job, pick up new ones.
class JobsScreen extends ConsumerStatefulWidget {
  const JobsScreen({super.key, required this.profile});
  final RiderProfile profile;

  @override
  ConsumerState<JobsScreen> createState() => _JobsScreenState();
}

class _JobsScreenState extends ConsumerState<JobsScreen> {
  Timer? _poll;
  final _accepting = <String>{};

  @override
  void initState() {
    super.initState();
    // The server still has us online (e.g. the app was restarted mid-shift): resume sharing location.
    if (widget.profile.isOnline) WidgetsBinding.instance.addPostFrameCallback((_) => ref.read(shiftProvider.notifier).goOnline());
    _poll = Timer.periodic(const Duration(seconds: 10), (_) {
      ref.invalidate(activeJobsProvider);
      ref.invalidate(returnTripsProvider);
      if (ref.read(shiftProvider).online) ref.invalidate(offersProvider);
    });
  }

  @override
  void dispose() {
    _poll?.cancel();
    super.dispose();
  }

  Future<void> _accept(RiderOffer o) async {
    setState(() => _accepting.add(o.id));
    try {
      await ref.read(apiClientProvider).post<void>('/rider/jobs/${o.id}/accept');
      if (mounted) showMessage(context, 'Job accepted. Head to ${o.pharmacyName}.');
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      ref.invalidate(activeJobsProvider);
      ref.invalidate(offersProvider);
      if (mounted) setState(() => _accepting.remove(o.id));
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final shift = ref.watch(shiftProvider);
    final active = ref.watch(activeJobsProvider);
    return RefreshIndicator(
      onRefresh: () async {
        ref.invalidate(activeJobsProvider);
        ref.invalidate(offersProvider);
      },
      child: ListView(
        padding: const EdgeInsets.fromLTRB(16, 12, 16, 24),
        children: [
          _ShiftCard(profile: widget.profile, shift: shift),
          const SizedBox(height: 16),
          for (final t in ref.watch(returnTripsProvider).value ?? const <ReturnTrip>[])
            Padding(
              padding: const EdgeInsets.only(bottom: 16),
              child: SurfaceCard(
                color: c.warning.withValues(alpha: 0.14),
                child: Row(
                  children: [
                    Icon(Icons.undo_rounded, color: c.warning),
                    const SizedBox(width: 12),
                    Expanded(
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text('Return ${shortRef(t.orderId)} to ${t.pharmacyName}', style: context.text.titleMedium),
                          if (t.pharmacyAddress != null) Text(t.pharmacyAddress!, style: TextStyle(color: c.muted)),
                        ],
                      ),
                    ),
                    Text('Pharmacy confirms', style: TextStyle(color: c.muted, fontSize: 12)),
                  ],
                ),
              ),
            ),
          active.when(
            skipLoadingOnRefresh: true,
            loading: () => const LoadingView(),
            error: (e, _) => Text(ApiException.from(e).message, style: TextStyle(color: c.danger)),
            data: (jobs) => Column(
              children: [
                for (final j in jobs)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 16),
                    child: ActiveJobCard(job: j),
                  ),
              ],
            ),
          ),
          if (shift.online) ...[
            const SectionHeader('Jobs near you'),
            ref
                .watch(offersProvider)
                .when(
                  skipLoadingOnRefresh: true,
                  loading: () => const LoadingView(),
                  error: (e, _) => Text(ApiException.from(e).message, style: TextStyle(color: c.danger)),
                  data: (offers) => offers.isEmpty
                      ? Padding(
                          padding: const EdgeInsets.symmetric(vertical: 24),
                          child: Text(
                            'No jobs within 5 km right now. Stay online: new jobs appear here when pharmacies pack orders.',
                            style: TextStyle(color: c.muted),
                            textAlign: TextAlign.center,
                          ),
                        )
                      : Column(
                          children: [
                            for (final o in offers)
                              Padding(
                                padding: const EdgeInsets.only(bottom: 10),
                                child: SurfaceCard(
                                  child: Row(
                                    children: [
                                      Expanded(
                                        child: Column(
                                          crossAxisAlignment: CrossAxisAlignment.start,
                                          children: [
                                            Text(o.pharmacyName, style: context.text.titleMedium),
                                            const SizedBox(height: 4),
                                            Wrap(
                                              spacing: 6,
                                              runSpacing: 6,
                                              children: [
                                                StatusPill('Earn ${naira(o.feeKobo)}', tone: Tone.good),
                                                StatusPill('${o.pickupKm} km to pickup'),
                                                StatusPill('${o.tripKm} km trip', tone: Tone.info),
                                                if (o.coldChain) const StatusPill('Cold box', tone: Tone.warn),
                                              ],
                                            ),
                                          ],
                                        ),
                                      ),
                                      const SizedBox(width: 12),
                                      FilledButton(
                                        style: compactButton,
                                        onPressed: _accepting.contains(o.id) ? null : () => _accept(o),
                                        child: const Text('Accept'),
                                      ),
                                    ],
                                  ),
                                ),
                              ),
                          ],
                        ),
                ),
          ],
        ],
      ),
    );
  }
}

class _ShiftCard extends ConsumerWidget {
  const _ShiftCard({required this.profile, required this.shift});
  final RiderProfile profile;
  final ShiftState shift;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final on = shift.online;
    return SurfaceCard(
      color: on ? c.ink : null,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Container(
                width: 12,
                height: 12,
                decoration: BoxDecoration(color: on ? c.success : c.muted, shape: BoxShape.circle),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: Text(on ? 'You are online' : 'You are offline', style: context.text.titleLarge?.copyWith(color: on ? c.onInk : c.ink)),
              ),
              Switch(
                value: on,
                onChanged: shift.busy
                    ? null
                    : (v) async {
                        if (!v) return ref.read(shiftProvider.notifier).goOffline();
                        if (await confirmShareLocation(context, ref)) await ref.read(shiftProvider.notifier).goOnline();
                      },
              ),
            ],
          ),
          const SizedBox(height: 4),
          Text(
            on
                ? (sharesInBackground(defaultTargetPlatform, web: kIsWeb)
                      ? 'Sharing your location while you work, even with the screen off. Go offline when you finish.'
                      : 'Sharing your location while you work. Keep this tab open.')
                : 'Go online to receive delivery jobs near you.',
            style: TextStyle(color: on ? c.onInk.withValues(alpha: 0.8) : c.muted),
          ),
          const SizedBox(height: 6),
          Text(
            [profile.vehicle, if (profile.plate != null) profile.plate!, if (profile.coldChain) 'Cold box'].join(' · '),
            style: TextStyle(color: on ? c.onInk.withValues(alpha: 0.7) : c.muted, fontSize: 12),
          ),
          if (shift.error != null)
            Padding(
              padding: const EdgeInsets.only(top: 8),
              child: Text(
                shift.error!,
                style: TextStyle(color: on ? c.onInk : c.danger, fontWeight: FontWeight.w600),
              ),
            ),
        ],
      ),
    );
  }
}

Future<void> _openDirections(BuildContext context, double lat, double lng) async {
  final url = Uri.parse('https://www.google.com/maps/dir/?api=1&destination=$lat,$lng&travelmode=driving');
  if (!await launchUrl(url, mode: LaunchMode.externalApplication) && context.mounted) showMessage(context, 'Could not open maps.');
}

Future<void> _call(BuildContext context, String? phone) async {
  if (phone == null) return showMessage(context, 'No phone number on file.');
  if (!await launchUrl(Uri.parse('tel:$phone')) && context.mounted) showMessage(context, 'Call $phone');
}

/// One job being carried: collect at the pharmacy, then deliver with the customer's code.
class ActiveJobCard extends ConsumerStatefulWidget {
  const ActiveJobCard({super.key, required this.job});
  final ActiveJob job;

  @override
  ConsumerState<ActiveJobCard> createState() => _ActiveJobCardState();
}

class _ActiveJobCardState extends ConsumerState<ActiveJobCard> {
  bool _busy = false;

  Future<void> _run(Future<void> Function(ApiClient api) action, String done) async {
    setState(() => _busy = true);
    try {
      await action(ref.read(apiClientProvider));
      if (mounted) showMessage(context, done);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      ref.invalidate(activeJobsProvider);
      ref.invalidate(historyProvider);
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _deliver() async {
    final j = widget.job;
    final code = await askText(
      context,
      title: 'Delivery code',
      label: 'Ask ${j.customerName ?? 'the customer'} to read it from their app',
      digitsOnly: true,
      minLength: 4,
      maxLength: 4,
      confirm: 'Complete delivery',
    );
    if (code == null) return;
    await _run((api) => api.post<void>('/rider/jobs/${j.id}/deliver', body: {'code': code}), 'Delivered. Well done.');
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final j = widget.job;
    final fix = ref.watch(shiftProvider).lastFix;
    final collect = !j.pickedUp;
    final (lat, lng) = collect ? (j.pickupLat, j.pickupLng) : (j.dropoffLat, j.dropoffLng);

    return SurfaceCard(
      padding: EdgeInsets.zero,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          SizedBox(
            height: 180,
            child: FlutterMap(
              key: ValueKey(j.status),
              options: MapOptions(
                initialCameraFit: CameraFit.bounds(
                  bounds: LatLngBounds.fromPoints([
                    LatLng(j.pickupLat, j.pickupLng),
                    LatLng(j.dropoffLat, j.dropoffLng),
                    if (fix != null) LatLng(fix.lat, fix.lng),
                  ]),
                  padding: const EdgeInsets.all(40),
                  maxZoom: 16,
                ),
                interactionOptions: const InteractionOptions(flags: InteractiveFlag.all & ~InteractiveFlag.rotate),
              ),
              children: [
                ...baseMapLayers(ref, userAgent: 'com.healthmarket.rider').take(1),
                MarkerLayer(
                  markers: [
                    _pin(LatLng(j.pickupLat, j.pickupLng), Icons.local_pharmacy_rounded, c.primary, contrastInk(c.primary)),
                    _pin(LatLng(j.dropoffLat, j.dropoffLng), Icons.home_rounded, c.surface, c.ink),
                    if (fix != null) _pin(LatLng(fix.lat, fix.lng), Icons.delivery_dining_rounded, c.ink, c.onInk),
                  ],
                ),
                ...baseMapLayers(ref, userAgent: 'com.healthmarket.rider').skip(1),
              ],
            ),
          ),
          Padding(
            padding: const EdgeInsets.all(16),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Wrap(
                  spacing: 8,
                  runSpacing: 6,
                  crossAxisAlignment: WrapCrossAlignment.center,
                  children: [
                    Text(shortRef(j.orderId), style: context.text.titleMedium),
                    StatusPill(collect ? '1 · Collect' : '2 · Deliver', tone: Tone.info),
                    if (j.coldChain) const StatusPill('Keep cold', tone: Tone.warn),
                    Text('${j.tripKm} km trip', style: TextStyle(color: c.muted, fontSize: 12)),
                  ],
                ),
                const SizedBox(height: 12),
                Text(collect ? 'Collect from' : 'Deliver to', style: TextStyle(color: c.muted, fontSize: 12)),
                Text(collect ? j.pharmacyName : (j.customerName ?? 'Customer'), style: context.text.titleLarge),
                if (collect && j.pharmacyAddress != null) Text(j.pharmacyAddress!),
                if (!collect) ...[
                  if (j.dropoffLine != null) Text(j.dropoffLine!),
                  if (j.dropoffLandmark != null) Text(j.dropoffLandmark!, style: TextStyle(color: c.muted)),
                ],
                const SizedBox(height: 12),
                Row(
                  children: [
                    Expanded(
                      child: OutlinedButton.icon(
                        onPressed: () => _call(context, collect ? j.pharmacyPhone : j.customerPhone),
                        icon: const Icon(Icons.call_outlined),
                        label: Text(collect ? 'Call pharmacy' : 'Call customer'),
                      ),
                    ),
                    const SizedBox(width: 10),
                    Expanded(
                      child: OutlinedButton.icon(
                        onPressed: () => _openDirections(context, lat, lng),
                        icon: const Icon(Icons.directions_outlined),
                        label: const Text('Directions'),
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 10),
                if (collect)
                  FilledButton.icon(
                    onPressed: _busy
                        ? null
                        : () => _run((api) => api.post<void>('/rider/jobs/${j.id}/pickup'), 'Collected. The customer can now follow you.'),
                    icon: const Icon(Icons.inventory_2_outlined),
                    label: const Text('I have collected the order'),
                  )
                else ...[
                  FilledButton.icon(
                    onPressed: _busy || j.attemptsLeft <= 0 ? null : _deliver,
                    icon: const Icon(Icons.pin_outlined),
                    label: const Text('Enter delivery code'),
                  ),
                  TextButton(
                    onPressed: _busy
                        ? null
                        : () async {
                            if (!await showFailSheet(context, j)) return;
                            ref.invalidate(returnTripsProvider);
                            ref.invalidate(activeJobsProvider);
                            if (context.mounted) showMessage(context, 'Reported. Take the order back to ${j.pharmacyName}.');
                          },
                    child: const Text('Could not deliver?'),
                  ),
                  if (j.handoverAttempts > 0)
                    Padding(
                      padding: const EdgeInsets.only(top: 8),
                      child: Text(
                        j.attemptsLeft > 0
                            ? '${j.handoverAttempts} wrong code${j.handoverAttempts == 1 ? '' : 's'}. ${j.attemptsLeft} attempt${j.attemptsLeft == 1 ? '' : 's'} left.'
                            : 'Too many wrong codes. Call support to complete this delivery.',
                        style: TextStyle(color: c.danger),
                      ),
                    ),
                ],
              ],
            ),
          ),
        ],
      ),
    );
  }

  static Marker _pin(LatLng at, IconData icon, Color bg, Color fg) => Marker(
    point: at,
    width: 36,
    height: 36,
    child: Container(
      decoration: BoxDecoration(
        color: bg,
        shape: BoxShape.circle,
        border: Border.all(color: Colors.white, width: 2),
      ),
      child: Icon(icon, size: 18, color: fg),
    ),
  );
}
