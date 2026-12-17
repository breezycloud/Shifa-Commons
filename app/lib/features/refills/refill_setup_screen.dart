import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:intl/intl.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../checkout/address_sheet.dart';
import '../prescriptions/prescription_providers.dart';
import 'payment_method_picker.dart';
import 'refill_providers.dart';

class RefillSetupArgs {
  const RefillSetupArgs({
    required this.pharmacyId,
    required this.pharmacyName,
    required this.items,
    required this.needsPrescription,
    this.prescriptionId,
  });

  factory RefillSetupArgs.fromOrder(Order o) => RefillSetupArgs(
    pharmacyId: o.pharmacyId,
    pharmacyName: o.pharmacyName,
    items: [for (final i in o.items) RefillPlanItem(productId: i.productId, name: i.productName, qty: i.qty)],
    needsPrescription: o.items.any((i) => i.rxRequired),
    prescriptionId: o.prescriptionId,
  );

  final String pharmacyId, pharmacyName;
  final List<RefillPlanItem> items;
  final bool needsPrescription;
  final String? prescriptionId;
}

/// Today's date in Abuja; the API wants the first refill strictly after today.
DateTime _abujaToday() {
  final t = toWat(DateTime.now());
  return DateTime(t.year, t.month, t.day);
}

class RefillSetupScreen extends ConsumerStatefulWidget {
  const RefillSetupScreen({super.key, required this.args});
  final RefillSetupArgs args;

  @override
  ConsumerState<RefillSetupScreen> createState() => _RefillSetupScreenState();
}

class _RefillSetupScreenState extends ConsumerState<RefillSetupScreen> {
  static const _intervals = [14, 28, 30, 60, 90];

  int _interval = 30;
  late DateTime _firstRun = _abujaToday().add(const Duration(days: 30));
  String? _addressId;
  String? _paymentId;
  late String? _prescriptionId = widget.args.prescriptionId;
  double _maxIncrease = 10;
  bool _busy = false;
  String? _error;

  Future<void> _pickDate() async {
    final first = _abujaToday().add(const Duration(days: 1));
    final picked = await showDatePicker(
      context: context,
      initialDate: _firstRun.isBefore(first) ? first : _firstRun,
      firstDate: first,
      lastDate: first.add(const Duration(days: 180)),
      helpText: 'First refill',
    );
    if (picked != null) setState(() => _firstRun = picked);
  }

  Future<void> _create() async {
    final a = widget.args;
    final addresses = ref.read(addressesProvider).value ?? const [];
    final address = addresses.where((x) => x.id == (_addressId ?? addresses.where((x) => x.isDefault).firstOrNull?.id)).firstOrNull;
    if (address == null) return setState(() => _error = 'Choose where we should deliver.');
    if (_paymentId == null) return setState(() => _error = 'Choose how to pay.');
    if (a.needsPrescription && _prescriptionId == null) return setState(() => _error = 'Choose an approved prescription.');

    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref
          .read(apiClientProvider)
          .post<Map<String, dynamic>>(
            '/refill-plans',
            body: {
              'pharmacyId': a.pharmacyId,
              'prescriptionId': a.needsPrescription ? _prescriptionId : null,
              'items': [
                for (final i in a.items) {'productId': i.productId, 'qty': i.qty},
              ],
              'intervalDays': _interval,
              'firstRunOn': DateFormat('yyyy-MM-dd').format(_firstRun),
              'paymentAuthorizationId': _paymentId,
              'deliveryAddress': address.toDelivery(),
              'maxPriceIncreasePercent': _maxIncrease.round(),
            },
          );
      ref.invalidate(refillPlansProvider);
      if (!mounted) return;
      showMessage(context, 'Refill set up. We will remind you 3 days before each one.');
      context.pushReplacement('/refills');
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
    final addresses = ref.watch(addressesProvider);
    final gap = const SizedBox(height: 20);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Refill automatically'),
      body: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 560),
          child: ListView(
            padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
            children: [
              SurfaceCard(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    for (final i in a.items) Text('${i.name} × ${i.qty}', style: context.text.titleMedium),
                    const SizedBox(height: 4),
                    Text(a.pharmacyName, style: TextStyle(color: c.muted)),
                  ],
                ),
              ),
              gap,
              const SectionHeader('How often'),
              Wrap(
                spacing: 8,
                runSpacing: 8,
                children: [
                  for (final d in _intervals)
                    ChoiceChip(
                      label: Text('Every $d days'),
                      selected: _interval == d,
                      onSelected: (_) => setState(() {
                        _interval = d;
                        _firstRun = _abujaToday().add(Duration(days: d));
                      }),
                    ),
                ],
              ),
              gap,
              const SectionHeader('First refill'),
              SurfaceCard(
                padding: EdgeInsets.zero,
                child: ListTile(
                  leading: const Icon(Icons.event_outlined),
                  title: Text(DateFormat('EEEE d MMMM yyyy').format(_firstRun)),
                  subtitle: const Text('Charged and sent to the pharmacy on this day'),
                  trailing: const Icon(Icons.edit_calendar_outlined),
                  onTap: _pickDate,
                ),
              ),
              gap,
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
                      Align(
                        alignment: Alignment.centerLeft,
                        child: TextButton.icon(
                          icon: const Icon(Icons.add_location_alt_outlined),
                          label: const Text('Add an address'),
                          onPressed: () async {
                            final added = await showAddAddressSheet(context);
                            if (added != null) setState(() => _addressId = added.id);
                          },
                        ),
                      ),
                    ],
                  ),
                ),
              ),
              gap,
              const SectionHeader('Pay with'),
              PaymentMethodPicker(selected: _paymentId, onChanged: (id) => setState(() => _paymentId = id)),
              if (a.needsPrescription) ...[
                gap,
                const SectionHeader('Prescription'),
                _PrescriptionChoice(selected: _prescriptionId, onChanged: (id) => setState(() => _prescriptionId = id)),
              ],
              gap,
              const SectionHeader('Price protection'),
              Text(
                _maxIncrease == 0
                    ? 'Ask me before charging if the price changes at all.'
                    : 'Charge automatically if the price rises by up to ${_maxIncrease.round()}%. A bigger rise waits for your OK.',
                style: TextStyle(color: c.muted),
              ),
              Slider(
                value: _maxIncrease,
                max: 30,
                divisions: 6,
                label: '${_maxIncrease.round()}%',
                onChanged: (v) => setState(() => _maxIncrease = v),
              ),
              if (_error != null)
                Padding(
                  padding: const EdgeInsets.only(top: 4),
                  child: Text(_error!, style: TextStyle(color: c.danger)),
                ),
              const SizedBox(height: 16),
              FilledButton.icon(
                onPressed: _busy ? null : _create,
                icon: const Icon(Icons.autorenew_rounded),
                label: Text(_busy ? 'Setting up…' : 'Start refills'),
              ),
              const SizedBox(height: 10),
              Text(
                'Before each refill we check your prescription, the stock and the price. Pause, skip or cancel any time.',
                style: TextStyle(color: c.muted, fontSize: 12),
                textAlign: TextAlign.center,
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _PrescriptionChoice extends ConsumerWidget {
  const _PrescriptionChoice({required this.selected, required this.onChanged});
  final String? selected;
  final ValueChanged<String?> onChanged;

  @override
  Widget build(BuildContext context, WidgetRef ref) => ref
      .watch(prescriptionsProvider)
      .when(
        loading: () => const LoadingView(),
        error: (e, _) => Text(ApiException.from(e).message),
        data: (list) {
          final usable = list.where((p) => p.usable).toList();
          if (usable.isEmpty) {
            return MessageView(
              icon: Icons.receipt_long_outlined,
              title: 'No approved prescription',
              body: 'Refills of prescription medicine need a valid prescription with refills left.',
              actionLabel: 'Upload prescription',
              onAction: () => context.push('/prescriptions'),
            );
          }
          return RadioGroup<String>(
            groupValue: usable.any((p) => p.id == selected) ? selected : null,
            onChanged: onChanged,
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
      );
}
