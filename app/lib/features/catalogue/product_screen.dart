import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/kora_bar.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/product_art.dart';
import '../../core/widgets/widgets.dart';
import '../checkout/checkout_screen.dart';
import 'catalogue_providers.dart';

class ProductScreen extends ConsumerStatefulWidget {
  const ProductScreen({super.key, required this.productId});
  final String productId;

  @override
  ConsumerState<ProductScreen> createState() => _ProductScreenState();
}

class _ProductScreenState extends ConsumerState<ProductScreen> {
  int _qty = 1;
  String? _pharmacyId;
  bool _expanded = false;

  @override
  Widget build(BuildContext context) {
    final product = ref.watch(productProvider(widget.productId));
    final offers = ref.watch(offersProvider(widget.productId));
    return Scaffold(
      appBar: const KoraAppBar(title: '', actionSvg: KoraIcons.heart, actionTooltip: 'Save'),
      body: product.when(
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.error_outline,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(productProvider(widget.productId)),
        ),
        data: (p) => LayoutBuilder(
          builder: (context, size) {
            final wide = size.maxWidth >= 900;
            final hero = _Hero(product: p);
            final details = _Details(
              product: p,
              offers: offers,
              qty: _qty,
              expanded: _expanded,
              selected: _pharmacyId,
              onQty: (q) => setState(() => _qty = q),
              onExpand: () => setState(() => _expanded = true),
              onSelect: (id) => setState(() => _pharmacyId = id),
            );
            return wide
                ? Padding(
                    padding: const EdgeInsets.all(24),
                    child: Row(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Expanded(child: hero),
                        const SizedBox(width: 32),
                        Expanded(child: SingleChildScrollView(child: details)),
                      ],
                    ),
                  )
                : ListView(padding: const EdgeInsets.fromLTRB(16, 0, 16, 24), children: [hero, const SizedBox(height: 20), details]);
          },
        ),
      ),
      bottomNavigationBar: product.hasValue && offers.hasValue && offers.value!.isNotEmpty
          ? SafeArea(
              minimum: const EdgeInsets.fromLTRB(16, 8, 16, 12),
              child: PillCta(
                svg: KoraIcons.bag,
                label: product.value!.rxRequired ? 'Choose prescription and buy' : 'Buy Now',
                onPressed: () {
                  final offer = offers.value!.firstWhere((o) => o.pharmacyId == _pharmacyId, orElse: () => offers.value!.first);
                  showCheckout(context, CheckoutArgs(product: product.value!, offer: offer, qty: _qty));
                },
              ),
            )
          : null,
    );
  }
}

class _Hero extends StatelessWidget {
  const _Hero({required this.product});
  final Product product;

  @override
  Widget build(BuildContext context) {
    final label = product.displayName.split(RegExp(r'\s+'));
    return product.imageUrl != null
        ? ClipRRect(borderRadius: BorderRadius.circular(32), child: AspectRatio(aspectRatio: 1.1, child: Image.network(product.imageUrl!, fit: BoxFit.contain)))
        : ProductTile(
            tone: ProductTone.of(product.id),
            label: [label.first, label.skip(1).join(' ')],
            height: 320,
            radius: 32,
          );
  }
}

class _Details extends StatelessWidget {
  const _Details({
    required this.product,
    required this.offers,
    required this.qty,
    required this.expanded,
    required this.selected,
    required this.onQty,
    required this.onExpand,
    required this.onSelect,
  });

  final Product product;
  final AsyncValue<List<Offer>> offers;
  final int qty;
  final bool expanded;
  final String? selected;
  final ValueChanged<int> onQty;
  final VoidCallback onExpand;
  final ValueChanged<String> onSelect;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final description = product.description ?? '';
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Row(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Expanded(
              child: Text(product.displayName, style: const TextStyle(fontSize: 34, fontWeight: FontWeight.w600, letterSpacing: -0.8, height: 1.1)),
            ),
            if (product.packSize != null)
              Text(
                product.packSize!,
                style: TextStyle(fontSize: 34, fontWeight: FontWeight.w300, color: c.muted, letterSpacing: -0.8, height: 1.1),
              ),
          ],
        ),
        const SizedBox(height: 8),
        Wrap(
          spacing: 6,
          runSpacing: 6,
          children: [
            if (product.rxRequired) const StatusPill('℞ Prescription required', tone: Tone.bad),
            if (product.nafdacNo != null) StatusPill('NAFDAC ${product.nafdacNo}', tone: Tone.good),
            if (product.category != null) StatusPill(product.category!),
          ],
        ),
        if (description.isNotEmpty) ...[
          const SizedBox(height: 12),
          GestureDetector(
            onTap: onExpand,
            child: Text.rich(
              TextSpan(
                children: [
                  TextSpan(
                    text: expanded || description.length <= 160 ? description : '${description.substring(0, 160)}…',
                    style: TextStyle(color: c.muted),
                  ),
                  if (!expanded && description.length > 160)
                    const TextSpan(
                      text: ' more',
                      style: TextStyle(fontWeight: FontWeight.w700),
                    ),
                ],
              ),
            ),
          ),
        ],
        const SizedBox(height: 20),
        offers.when(
          loading: () => const LoadingView(),
          error: (e, _) => Text(ApiException.from(e).message, style: TextStyle(color: c.danger)),
          data: (list) {
            if (list.isEmpty) {
              return const MessageView(
                icon: Icons.inventory_2_outlined,
                title: 'Not in stock nearby',
                body: 'No pharmacy within 15 km has this in stock right now.',
              );
            }
            final chosen = list.firstWhere((o) => o.pharmacyId == selected, orElse: () => list.first);
            return Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Expanded(child: Text(naira(chosen.priceKobo * qty), style: const TextStyle(fontSize: 38, fontWeight: FontWeight.w800, letterSpacing: -1))),
                    _Stepper(qty: qty, max: chosen.stockQty.clamp(1, 100), onChanged: onQty),
                  ],
                ),
                const SizedBox(height: 16),
                SectionHeader('Available at ${list.length} ${list.length == 1 ? 'pharmacy' : 'pharmacies'}'),
                const SizedBox(height: 8),
                for (final o in list)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 8),
                    child: SurfaceCard(
                      padding: const EdgeInsets.all(14),
                      color: o.pharmacyId == chosen.pharmacyId ? c.primarySoft : null,
                      onTap: () => onSelect(o.pharmacyId),
                      child: Row(
                        children: [
                          Icon(o.pharmacyId == chosen.pharmacyId ? Icons.radio_button_checked : Icons.radio_button_off, color: c.ink, size: 22),
                          const SizedBox(width: 12),
                          Expanded(
                            child: Column(
                              crossAxisAlignment: CrossAxisAlignment.start,
                              children: [
                                Text(o.pharmacyName, style: const TextStyle(fontWeight: FontWeight.w600)),
                                Text(
                                  '${o.distanceKm} km${o.area != null ? ' · ${o.area}' : ''}${o.isOpen24h ? ' · Open 24h' : ''}',
                                  style: TextStyle(color: c.muted, fontSize: 13),
                                ),
                              ],
                            ),
                          ),
                          Text(naira(o.priceKobo), style: const TextStyle(fontWeight: FontWeight.w700)),
                        ],
                      ),
                    ),
                  ),
              ],
            );
          },
        ),
      ],
    );
  }
}

class _Stepper extends StatelessWidget {
  const _Stepper({required this.qty, required this.max, required this.onChanged});
  final int qty, max;
  final ValueChanged<int> onChanged;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Container(
      padding: const EdgeInsets.all(4),
      decoration: BoxDecoration(color: c.surface, borderRadius: BorderRadius.circular(999)),
      child: Row(
        mainAxisSize: MainAxisSize.min,
        children: [
          RoundIconButton(svg: KoraIcons.minus, tooltip: 'Fewer', size: 40, onPressed: qty > 1 ? () => onChanged(qty - 1) : null),
          SizedBox(
            width: 36,
            child: Text(
              '$qty',
              textAlign: TextAlign.center,
              style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w600),
            ),
          ),
          RoundIconButton(svg: KoraIcons.plus, tooltip: 'More', size: 40, filled: true, onPressed: qty < max ? () => onChanged(qty + 1) : null),
        ],
      ),
    );
  }
}
