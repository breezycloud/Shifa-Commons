import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/payments.dart';
import '../../core/public_config.dart';
import '../../core/format.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../prescriptions/prescription_providers.dart';
import 'address_sheet.dart';
import '../profile/who_for.dart';

class CheckoutArgs {
  const CheckoutArgs({required this.product, required this.offer, required this.qty});
  final Product product;
  final Offer offer;
  final int qty;
}

class CheckoutScreen extends ConsumerStatefulWidget {
  const CheckoutScreen({super.key, required this.args, this.sheet = false});
  final CheckoutArgs args;

  /// Shown as a bottom sheet over the product page (the prototype's checkout) rather than a full page.
  final bool sheet;

  @override
  ConsumerState<CheckoutScreen> createState() => _CheckoutScreenState();
}

class _CheckoutScreenState extends ConsumerState<CheckoutScreen> {
  // One key per checkout: a retried tap creates the same order, never a second one.
  final _orderKey = ApiClient.newIdempotencyKey();
  final _payKey = ApiClient.newIdempotencyKey();
  String _fulfilment = 'pickup';
  String? _addressId;
  String? _prescriptionId;
  String? _forId;
  bool _saveCard = false;
  bool _busy = false;
  String? _error;
  final _voucher = TextEditingController();
  String? _appliedVoucherCode;
  String? _voucherProgram;
  int _subsidyKobo = 0;
  bool _checkingVoucher = false;

  @override
  void dispose() {
    _voucher.dispose();
    super.dispose();
  }

  Future<void> _applyVoucher(int subtotalKobo) async {
    final code = _voucher.text.trim();
    if (code.isEmpty) return;
    setState(() {
      _checkingVoucher = true;
      _error = null;
    });
    try {
      final res = await ref.read(apiClientProvider).get<Map<String, dynamic>>(
        '/vouchers/validate',
        query: {'code': code, 'amountKobo': subtotalKobo},
      );
      setState(() {
        _appliedVoucherCode = res['code'] as String;
        _voucherProgram = res['programName'] as String;
        _subsidyKobo = (res['subsidyKobo'] as num).toInt();
      });
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _checkingVoucher = false);
    }
  }

  Future<void> _placeAndPay() async {
    final a = widget.args;
    final addresses = ref.read(addressesProvider).value ?? const [];
    final chosenId = _addressId ?? addresses.where((x) => x.isDefault).firstOrNull?.id;
    final address = addresses.where((x) => x.id == chosenId).firstOrNull;
    if (_fulfilment == 'delivery' && address == null) return setState(() => _error = 'Choose a delivery address.');
    if (a.product.rxRequired && _prescriptionId == null) return setState(() => _error = 'Choose an approved prescription.');

    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final order = await ref
          .read(apiClientProvider)
          .post<Map<String, dynamic>>(
            '/orders',
            idempotencyKey: _orderKey,
            body: {
              'pharmacyId': a.offer.pharmacyId,
              'items': [
                {'productId': a.product.id, 'qty': a.qty},
              ],
              'fulfilment': _fulfilment,
              if (_fulfilment == 'delivery') 'deliveryAddress': address!.toDelivery(),
              if (_prescriptionId != null) 'prescriptionId': _prescriptionId,
              if (_forId != null) 'dependantId': _forId,
            },
          );
      final orderId = order['id'] as String;
      if (!mounted) return;
      await startPayment(
        context,
        ref,
        '/orders/$orderId/pay',
        idempotencyKey: _payKey,
        saveCard: _saveCard,
        voucherCode: _appliedVoucherCode,
      );
      if (!mounted) return;
      if (widget.sheet) Navigator.of(context).pop();
      context.go('/orders/$orderId');
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final a = widget.args;
    final cfg = ref.watch(activePublicConfigProvider);
    final addresses = ref.watch(addressesProvider);
    final subtotal = a.offer.priceKobo * a.qty;
    final afterSubsidy = (subtotal - _subsidyKobo).clamp(0, subtotal);
    final list = ListView(
      shrinkWrap: widget.sheet,
      padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
      children: [
        SurfaceCard(
          child: Row(
            children: [
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text('${a.product.displayName} × ${a.qty}', style: context.text.titleMedium),
                    Text(a.offer.pharmacyName, style: TextStyle(color: c.muted)),
                  ],
                ),
              ),
              Price(subtotal),
            ],
          ),
        ),
        const SizedBox(height: 16),
        WhoIsItFor(value: _forId, onChanged: (v) => setState(() => _forId = v), hint: 'The pharmacist sees who the medicine is for.'),
        SegmentedButton<String>(
          segments: const [
            ButtonSegment(value: 'pickup', icon: Icon(Icons.storefront_outlined), label: Text('Pick up')),
            ButtonSegment(value: 'delivery', icon: Icon(Icons.delivery_dining_outlined), label: Text('Delivery')),
          ],
          selected: {_fulfilment},
          onSelectionChanged: (s) => setState(() => _fulfilment = s.first),
        ),
        if (_fulfilment == 'delivery') ...[
          const SizedBox(height: 16),
          const SectionHeader('Deliver to'),
          addresses.when(
            loading: () => const LoadingView(),
            error: (e, _) => Text(ApiException.from(e).message, style: TextStyle(color: c.danger)),
            data: (list) => RadioGroup<String>(
              groupValue: _addressId ?? list.where((x) => x.isDefault).firstOrNull?.id,
              onChanged: (v) => setState(() => _addressId = v),
              child: Column(
                children: [
                  for (final ad in list)
                    RadioListTile<String>(
                      value: ad.id,
                      title: Text(ad.label),
                      subtitle: Text([ad.line1, if (ad.landmark != null) ad.landmark].join(' · ')),
                    ),
                  TextButton.icon(
                    icon: const Icon(Icons.add_location_alt_outlined),
                    label: const Text('Add an address'),
                    onPressed: () async {
                      final added = await showAddAddressSheet(context);
                      if (added != null) setState(() => _addressId = added.id);
                    },
                  ),
                ],
              ),
            ),
          ),
          Text('The delivery fee is calculated from the distance when you place the order.', style: TextStyle(color: c.muted, fontSize: 13)),
        ],
        if (a.product.rxRequired) ...[
          const SizedBox(height: 16),
          const SectionHeader('Prescription'),
          ref
              .watch(prescriptionsProvider)
              .when(
                loading: () => const LoadingView(),
                error: (e, _) => Text(ApiException.from(e).message),
                data: (list) {
                  final usable = list.where((p) => p.usable).toList();
                  if (usable.isEmpty) {
                    return MessageView(
                      icon: Icons.receipt_long_outlined,
                      title: 'No approved prescription yet',
                      body: 'Upload a photo of your prescription; a pharmacist reviews it, usually within minutes.',
                      actionLabel: 'Upload prescription',
                      onAction: () => context.push('/prescriptions'),
                    );
                  }
                  return RadioGroup<String>(
                    groupValue: _prescriptionId,
                    onChanged: (v) => setState(() => _prescriptionId = v),
                    child: Column(
                      children: [
                        for (final p in usable)
                          RadioListTile<String>(
                            value: p.id,
                            title: Text(p.prescriberName ?? 'Prescription'),
                            subtitle: Text(
                              'Valid until ${p.validUntil == null ? '-' : watDate(p.validUntil!)} · ${p.refillsAllowed + 1 - p.refillsUsed} fill(s) left',
                            ),
                          ),
                      ],
                    ),
                  );
                },
              ),
        ],
        if (cfg.vouchersEnabled) ...[
          const SizedBox(height: 12),
          SurfaceCard(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text('Program voucher / subsidy code', style: context.text.titleSmall),
                const SizedBox(height: 8),
                if (_appliedVoucherCode != null)
                  Row(
                    children: [
                      Expanded(
                        child: Text(
                          '$_voucherProgram ($_appliedVoucherCode): -${naira(_subsidyKobo)} · Subtotal due: ${naira(afterSubsidy)}',
                          style: TextStyle(color: c.primary, fontWeight: FontWeight.w600),
                        ),
                      ),
                      TextButton(
                        onPressed: _busy
                            ? null
                            : () => setState(() {
                                _appliedVoucherCode = null;
                                _voucherProgram = null;
                                _subsidyKobo = 0;
                                _voucher.clear();
                              }),
                        child: const Text('Remove'),
                      ),
                    ],
                  )
                else
                  Row(
                    children: [
                      Expanded(
                        child: TextField(
                          key: const Key('voucher-code-input'),
                          controller: _voucher,
                          textCapitalization: TextCapitalization.characters,
                          decoration: const InputDecoration(hintText: 'e.g. MATERNAL100', isDense: true),
                        ),
                      ),
                      const SizedBox(width: 8),
                      OutlinedButton(
                        key: const Key('voucher-apply-btn'),
                        style: OutlinedButton.styleFrom(minimumSize: const Size(84, 48)),
                        onPressed: _busy || _checkingVoucher ? null : () => _applyVoucher(subtotal),
                        child: Text(_checkingVoucher ? 'Checking…' : 'Apply'),
                      ),
                    ],
                  ),
              ],
            ),
          ),
        ],
        const SizedBox(height: 8),
        if (!cfg.commonsMode)
          CheckboxListTile(
            value: _saveCard,
            onChanged: (v) => setState(() => _saveCard = v ?? false),
            title: const Text('Save my card for refills'),
            subtitle: const Text('Stored securely by the payment provider. Remove it any time.'),
            controlAffinity: ListTileControlAffinity.leading,
          ),
        if (_error != null)
          Padding(
            padding: const EdgeInsets.only(top: 8),
            child: Text(_error!, style: TextStyle(color: c.danger)),
          ),
        const SizedBox(height: 16),
        FilledButton.icon(
          onPressed: _busy ? null : _placeAndPay,
          icon: const Icon(Icons.lock_outline_rounded),
          label: Text(_busy ? 'Placing order…' : 'Place order and pay'),
        ),
        const SizedBox(height: 10),
        Text(
          cfg.commonsMode
              ? 'Prices are set by the pharmacy or clinic. Zero ${cfg.name} platform fee is charged.'
              : 'Prices are confirmed by the pharmacy when you place the order; the total includes delivery and a small service fee.',
          style: TextStyle(color: c.muted, fontSize: 12),
          textAlign: TextAlign.center,
        ),
      ],
    );
    if (widget.sheet) {
      return SafeArea(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            const Padding(
              padding: EdgeInsets.only(bottom: 4),
              child: Text('Checkout', style: TextStyle(fontSize: 19, fontWeight: FontWeight.w600)),
            ),
            Flexible(child: list),
          ],
        ),
      );
    }
    return Scaffold(
      appBar: const KoraAppBar(title: 'Checkout'),
      body: Center(
        child: ConstrainedBox(constraints: const BoxConstraints(maxWidth: 560), child: list),
      ),
    );
  }
}

/// Opens checkout as a bottom sheet over the current page.
Future<void> showCheckout(BuildContext context, CheckoutArgs args) => showModalBottomSheet<void>(
  context: context,
  useRootNavigator: true,
  isScrollControlled: true,
  constraints: BoxConstraints(maxWidth: 600, maxHeight: MediaQuery.sizeOf(context).height * 0.92),
  builder: (_) => CheckoutScreen(args: args, sheet: true),
);
