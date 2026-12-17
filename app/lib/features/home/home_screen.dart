import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/public_config.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/kora_bar.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/product_art.dart';
import '../../core/widgets/widgets.dart';
import '../catalogue/catalogue_providers.dart';
import '../checkout/address_sheet.dart';
import '../consults/consult_providers.dart';
import '../labs/lab_bookings_screen.dart';
import '../labs/lab_providers.dart';
import '../orders/order_providers.dart';
import '../refills/refill_providers.dart';

class HomeScreen extends ConsumerWidget {
  const HomeScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    ref.watch(publicConfigProvider);
    return Scaffold(
      body: SafeArea(
        child: RefreshIndicator(
          onRefresh: () async {
            ref.invalidate(ordersProvider);
            ref.invalidate(nearbyPharmaciesProvider);
            ref.invalidate(popularProductsProvider);
            ref.invalidate(addressesProvider);
            ref.invalidate(refillPlansProvider);
            ref.invalidate(consultsProvider);
            ref.invalidate(labBookingsProvider);
          },
          child: LayoutBuilder(
            builder: (context, size) {
              final wide = size.maxWidth >= 1000;
              final primary = <Widget>[
                const _Header(),
                const SizedBox(height: 20),
                const _Hero(),
                const SizedBox(height: 16),
                const _SearchPill(),
                const SizedBox(height: 16),
                _Chips(wide: wide),
                const SizedBox(height: 14),
                const _MiniChips(),
                const SizedBox(height: 20),
                const _Popular(),
              ];
              final secondary = <Widget>[
                const _RefillAlert(),
                const _NextAppointment(),
                const _ActiveOrder(),
                const _Nearby(),
              ];
              return wide
                  ? SingleChildScrollView(
                      physics: const AlwaysScrollableScrollPhysics(),
                      padding: const EdgeInsets.all(32),
                      child: Row(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Expanded(flex: 5, child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: primary)),
                          const SizedBox(width: 28),
                          Expanded(flex: 4, child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: secondary)),
                        ],
                      ),
                    )
                  : Center(
                      child: ConstrainedBox(
                        constraints: const BoxConstraints(maxWidth: 560),
                        child: ListView(
                          padding: const EdgeInsets.fromLTRB(16, 12, 16, 24),
                          children: [...primary, const SizedBox(height: 20), ...secondary],
                        ),
                      ),
                    );
            },
          ),
        ),
      ),
    );
  }
}

String _initials(String? name) {
  final parts = (name ?? '').trim().split(RegExp(r'\s+')).where((p) => p.isNotEmpty).toList();
  if (parts.isEmpty) return 'S';
  return (parts.first[0] + (parts.length > 1 ? parts.last[0] : '')).toUpperCase();
}

/// Initials avatar, the greeting with the delivery place, and the bell.
class _Header extends ConsumerWidget {
  const _Header();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final me = ref.watch(meProvider).value;
    final place = ref.watch(placeProvider);
    return Row(
      children: [
        InkWell(
          customBorder: const CircleBorder(),
          onTap: () => context.go('/profile'),
          child: Container(
            width: 52,
            height: 52,
            alignment: Alignment.center,
            decoration: BoxDecoration(color: c.accentSoft, shape: BoxShape.circle),
            child: Text(_initials(me?.fullName), style: TextStyle(fontWeight: FontWeight.w700, color: c.ink)),
          ),
        ),
        const SizedBox(width: 12),
        Expanded(
          child: InkWell(
            onTap: place.isFallback ? () => showAddAddressSheet(context) : null,
            child: ConstrainedBox(
              constraints: const BoxConstraints(minHeight: 48),
              child: Column(
                mainAxisAlignment: MainAxisAlignment.center,
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(me?.fullName ?? 'Welcome', maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w600)),
                  Row(
                    children: [
                      KoraIcon(KoraIcons.pin, size: 15, color: c.muted),
                      const SizedBox(width: 4),
                      Expanded(
                        child: Text(
                          place.isFallback ? '${place.label} · set address' : place.label,
                          maxLines: 1,
                          overflow: TextOverflow.ellipsis,
                          style: TextStyle(fontSize: 13, color: c.muted),
                        ),
                      ),
                    ],
                  ),
                ],
              ),
            ),
          ),
        ),
        const SizedBox(width: 12),
        RoundIconButton(svg: KoraIcons.bell, tooltip: 'Your orders', onPressed: () => context.go('/orders')),
      ],
    );
  }
}

class _Hero extends StatelessWidget {
  const _Hero();

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final size = (MediaQuery.sizeOf(context).width * 0.084).clamp(30.0, 40.0);
    return Row(
      crossAxisAlignment: CrossAxisAlignment.center,
      children: [
        Expanded(
          child: Text.rich(
            TextSpan(
              children: [
                TextSpan(text: 'Find Your\n', style: TextStyle(fontWeight: FontWeight.w300, color: c.muted)),
                const TextSpan(text: 'Medicines Fast', style: TextStyle(fontWeight: FontWeight.w600)),
              ],
              style: TextStyle(fontSize: size, height: 1.12, letterSpacing: -0.8, color: c.ink),
            ),
          ),
        ),
        Material(
          color: c.ink,
          borderRadius: BorderRadius.circular(24),
          child: InkWell(
            borderRadius: BorderRadius.circular(24),
            onTap: () => context.push('/search'),
            child: SizedBox.square(dimension: 68, child: Center(child: KoraIcon(KoraIcons.search, size: 26, color: c.onInk))),
          ),
        ),
      ],
    );
  }
}

class _SearchPill extends StatelessWidget {
  const _SearchPill();

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Material(
      color: c.surface,
      shape: const StadiumBorder(),
      child: InkWell(
        customBorder: const StadiumBorder(),
        onTap: () => context.push('/search'),
        child: Container(
          height: 56,
          padding: const EdgeInsets.only(left: 20, right: 8),
          child: Row(
            children: [
              KoraIcon(KoraIcons.search, size: 20, color: c.muted),
              const SizedBox(width: 12),
              Expanded(child: Text('Search medicines, vitamins…', style: TextStyle(fontSize: 15, color: c.muted))),
              Container(
                padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 9),
                decoration: BoxDecoration(color: c.primarySoft, borderRadius: BorderRadius.circular(999)),
                child: Row(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    KoraIcon(KoraIcons.pin, size: 14, color: c.ink),
                    const SizedBox(width: 6),
                    const Text('Near me', style: TextStyle(fontSize: 12.5, fontWeight: FontWeight.w600)),
                  ],
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

/// The four big actions, two by two.
class _Chips extends StatelessWidget {
  const _Chips({required this.wide});

  final bool wide;

  @override
  Widget build(BuildContext context) {
    final items = [
      QuickAction(svg: KoraIcons.cam, label: 'Upload', onTap: () => context.push('/prescriptions')),
      QuickAction(svg: KoraIcons.bag, label: 'Order', onTap: () => context.push('/search')),
      QuickAction(svg: KoraIcons.store, label: 'Pharmacy', onTap: () => context.push('/search')),
      QuickAction(svg: KoraIcons.clock, label: 'Reminder', onTap: () => context.push('/refills')),
    ];
    return GridView.count(
      crossAxisCount: 2,
      shrinkWrap: true,
      physics: const NeverScrollableScrollPhysics(),
      mainAxisSpacing: 10,
      crossAxisSpacing: 10,
      mainAxisExtent: 56,
      children: items,
    );
  }
}

/// The smaller scrolling shortcuts under the big four.
class _MiniChips extends StatelessWidget {
  const _MiniChips();

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    Widget mini(String svg, String label, String route, {bool go = false}) => Padding(
      padding: const EdgeInsets.only(right: 8),
      child: Material(
        color: c.surface,
        shape: const StadiumBorder(),
        child: InkWell(
          customBorder: const StadiumBorder(),
          onTap: () => go ? context.go(route) : context.push(route),
          child: Padding(
            padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 11),
            child: Row(
              mainAxisSize: MainAxisSize.min,
              children: [
                KoraIcon(svg, size: 17, color: c.ink),
                const SizedBox(width: 8),
                Text(label, style: const TextStyle(fontSize: 13.5, fontWeight: FontWeight.w500)),
              ],
            ),
          ),
        ),
      ),
    );
    return SizedBox(
      height: 44,
      child: ListView(
        scrollDirection: Axis.horizontal,
        children: [
          mini(KoraIcons.steth, 'See a doctor', '/doctors'),
          mini(KoraIcons.flask, 'Home lab test', '/labs'),
          mini(KoraIcons.ai, 'Ask AI', '/assistant', go: true),
          mini(KoraIcons.repeat, 'Refill plans', '/refills'),
        ],
      ),
    );
  }
}

List<String> _bottleLabel(String name) {
  final words = name.split(RegExp(r'\s+'));
  if (words.length == 1) return [words.first, ''];
  return [words.first, words.skip(1).join(' ')];
}

/// The horizontal product carousel from the prototype, fed by what is in stock near the user.
class _Popular extends ConsumerWidget {
  const _Popular();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final popular = ref.watch(popularProductsProvider);
    final items = popular.value ?? const <SearchHit>[];
    if (items.isEmpty) return const SizedBox.shrink();
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        SectionHeader('In stock near you', action: 'See all', onAction: () => context.push('/search')),
        const SizedBox(height: 10),
        SizedBox(
          height: 340,
          child: ListView.separated(
            scrollDirection: Axis.horizontal,
            itemCount: items.length,
            separatorBuilder: (_, _) => const SizedBox(width: 14),
            itemBuilder: (_, i) => _ProductTileCard(hit: items[i]),
          ),
        ),
      ],
    );
  }
}

class _ProductTileCard extends StatelessWidget {
  const _ProductTileCard({required this.hit});

  final SearchHit hit;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final tone = ProductTone.of(hit.productId);
    final label = _bottleLabel(hit.name);
    return SizedBox(
      width: 232,
      child: Material(
        color: c.surface,
        borderRadius: BorderRadius.circular(32),
        clipBehavior: Clip.antiAlias,
        child: InkWell(
          onTap: () => context.push('/product/${hit.productId}'),
          child: Padding(
            padding: const EdgeInsets.all(8),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Stack(
                  children: [
                    ProductTile(tone: tone, label: label, radius: 26),
                    Positioned(
                      top: 10,
                      right: 10,
                      child: Container(
                        width: 36,
                        height: 36,
                        decoration: BoxDecoration(color: Colors.white.withValues(alpha: 0.85), shape: BoxShape.circle),
                        child: const Center(child: KoraIcon(KoraIcons.heart, size: 17, color: Color(0xFF16181D))),
                      ),
                    ),
                  ],
                ),
                Padding(
                  padding: const EdgeInsets.fromLTRB(10, 12, 10, 0),
                  child: Text(
                    [hit.name, if (hit.strength != null) hit.strength!].join(' '),
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: const TextStyle(fontSize: 20, fontWeight: FontWeight.w500, letterSpacing: -0.3),
                  ),
                ),
                const Spacer(),
                Padding(
                  padding: const EdgeInsets.fromLTRB(10, 0, 0, 2),
                  child: Row(
                    children: [
                      Expanded(
                        child: FittedBox(
                          fit: BoxFit.scaleDown,
                          alignment: Alignment.centerLeft,
                          child: Text(naira(hit.minPriceKobo), style: const TextStyle(fontSize: 28, fontWeight: FontWeight.w800, letterSpacing: -0.6)),
                        ),
                      ),
                      Material(
                        color: tone.button,
                        borderRadius: BorderRadius.circular(22),
                        child: const SizedBox(width: 64, height: 52, child: Center(child: KoraIcon(KoraIcons.bag, size: 22, color: Colors.white))),
                      ),
                    ],
                  ),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

/// Shown only when a refill is on hold and needs the patient (price rise, failed card, expired prescription…).
class _RefillAlert extends ConsumerWidget {
  const _RefillAlert();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final held = ref.watch(refillPlansProvider).value?.where((p) => p.onHold).toList() ?? const [];
    if (held.isEmpty) return const SizedBox.shrink();
    return Padding(
      padding: const EdgeInsets.only(bottom: 16),
      child: SurfaceCard(
        color: c.warning.withValues(alpha: 0.12),
        onTap: () => context.push('/refills'),
        child: Row(
          children: [
            Icon(Icons.autorenew_rounded, color: c.warning),
            const SizedBox(width: 12),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(held.length == 1 ? 'A refill needs you' : '${held.length} refills need you', style: context.text.titleMedium),
                  Text(
                    explainHold(held.first).$1,
                    style: TextStyle(color: c.muted, fontSize: 13),
                    maxLines: 2,
                    overflow: TextOverflow.ellipsis,
                  ),
                ],
              ),
            ),
            const Icon(Icons.chevron_right),
          ],
        ),
      ),
    );
  }
}

/// The soonest confirmed consultation or lab collection, if any.
class _NextAppointment extends ConsumerWidget {
  const _NextAppointment();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final now = DateTime.now();
    final consult = (ref.watch(consultsProvider).value ?? const <Consult>[])
        .where((x) => (x.status == 'confirmed' || x.status == 'in_progress') && x.endsAt.isAfter(now))
        .fold<Consult?>(null, (a, b) => a == null || b.startsAt.isBefore(a.startsAt) ? b : a);
    final lab = (ref.watch(labBookingsProvider).value ?? const <LabBooking>[])
        .where((x) => x.status == 'confirmed' && x.windowEnd.isAfter(now))
        .fold<LabBooking?>(null, (a, b) => a == null || b.windowStart.isBefore(a.windowStart) ? b : a);
    if (consult == null && lab == null) return const SizedBox.shrink();
    final showConsult = consult != null && (lab == null || consult.startsAt.isBefore(lab.windowStart));

    return Padding(
      padding: const EdgeInsets.only(bottom: 16),
      child: SurfaceCard(
        color: c.primarySoft,
        onTap: () => context.push(showConsult ? '/consults/${consult.id}' : '/lab-bookings/${lab!.id}'),
        child: Row(
          children: [
            Icon(showConsult ? Icons.medical_services_outlined : Icons.biotech_outlined),
            const SizedBox(width: 12),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text('NEXT APPOINTMENT', style: context.text.labelSmall),
                  Text(showConsult ? consult.doctorName : lab!.tests, style: context.text.titleMedium, maxLines: 1, overflow: TextOverflow.ellipsis),
                  Text(
                    showConsult ? '${consultModeLabel(consult.mode)} · ${watDateTime(consult.startsAt)}' : '${lab!.labName} · ${labWindow(lab)}',
                    style: TextStyle(color: c.muted, fontSize: 13),
                  ),
                ],
              ),
            ),
            const Icon(Icons.chevron_right),
          ],
        ),
      ),
    );
  }
}

int _orderStage(String status) => switch (status) {
  'placed' || 'pending_payment' => 1,
  'accepted' => 2,
  'preparing' || 'ready' => 3,
  'out_for_delivery' => 4,
  _ => 5,
};

class _ActiveOrder extends ConsumerWidget {
  const _ActiveOrder();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final active = ref.watch(ordersProvider).value?.items.where((o) => !terminalOrderStatuses.contains(o.status)).firstOrNull;
    if (active == null) return const SizedBox.shrink();
    final stage = _orderStage(active.status);
    return Padding(
      padding: const EdgeInsets.only(bottom: 16),
      child: SurfaceCard(
        onTap: () => context.push('/orders/${active.id}'),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                const Expanded(child: Eyebrow('Active order')),
                StatusPill(humanStatus(active.status), tone: StatusPill.toneFor(active.status)),
              ],
            ),
            const SizedBox(height: 8),
            Text(active.pharmacyName, style: const TextStyle(fontSize: 19, fontWeight: FontWeight.w600)),
            const SizedBox(height: 2),
            Text('${active.itemCount} item${active.itemCount == 1 ? '' : 's'} · ${naira(active.totalKobo)}', style: TextStyle(color: c.muted)),
            const SizedBox(height: 14),
            Row(
              children: [
                for (var i = 1; i <= 5; i++)
                  Expanded(
                    child: Container(
                      height: 6,
                      margin: EdgeInsets.only(right: i == 5 ? 0 : 6),
                      decoration: BoxDecoration(color: i <= stage ? c.primary : c.line, borderRadius: BorderRadius.circular(3)),
                    ),
                  ),
              ],
            ),
            const SizedBox(height: 14),
            Row(
              children: [
                Expanded(child: Text(orderRef(active.id), style: TextStyle(color: c.muted, fontSize: 13))),
                Container(
                  padding: const EdgeInsets.symmetric(horizontal: 18, vertical: 11),
                  decoration: BoxDecoration(color: c.ink, borderRadius: BorderRadius.circular(999)),
                  child: Text('Track', style: TextStyle(color: c.onInk, fontWeight: FontWeight.w600, fontSize: 14)),
                ),
              ],
            ),
          ],
        ),
      ),
    );
  }
}

class _Nearby extends ConsumerWidget {
  const _Nearby();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final nearby = ref.watch(nearbyPharmaciesProvider);
    return SurfaceCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          const SectionHeader('Pharmacies near you'),
          const SizedBox(height: 6),
          nearby.when(
            loading: () => const LoadingView(),
            error: (e, _) => Text(ApiException.from(e).message, style: TextStyle(color: c.danger)),
            data: (list) => list.isEmpty
                ? Padding(
                    padding: const EdgeInsets.symmetric(vertical: 12),
                    child: Text('No partner pharmacy within 10 km yet.', style: TextStyle(color: c.muted)),
                  )
                : Column(
                    children: [
                      for (final p in list.take(6))
                        Padding(
                          padding: const EdgeInsets.symmetric(vertical: 8),
                          child: Row(
                            children: [
                              Container(
                                width: 48,
                                height: 48,
                                alignment: Alignment.center,
                                decoration: BoxDecoration(color: ProductTone.of(p.id).soft, borderRadius: BorderRadius.circular(16)),
                                child: Text(p.name[0], style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 18)),
                              ),
                              const SizedBox(width: 12),
                              Expanded(
                                child: Column(
                                  crossAxisAlignment: CrossAxisAlignment.start,
                                  children: [
                                    Text(p.name, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 15.5)),
                                    Text('${p.area ?? p.addressLine}${p.isOpen24h ? ' · Open 24h' : ''}', maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(color: c.muted, fontSize: 13)),
                                  ],
                                ),
                              ),
                              const SizedBox(width: 8),
                              Text('${p.distanceKm} km', style: const TextStyle(fontWeight: FontWeight.w600)),
                            ],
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
