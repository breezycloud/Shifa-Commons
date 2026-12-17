import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:intl/intl.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/payments.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../checkout/address_sheet.dart';
import 'lab_providers.dart';
import '../profile/who_for.dart';

/// Two-hour collection windows (Abuja time). The API allows up to 4 hours, booked at least an hour ahead.
const _windows = [(7, 9), (9, 11), (11, 13), (13, 15), (15, 17)];

class LabBookScreen extends ConsumerStatefulWidget {
  const LabBookScreen({super.key, required this.tests});
  final List<LabTest> tests;

  @override
  ConsumerState<LabBookScreen> createState() => _LabBookScreenState();
}

class _LabBookScreenState extends ConsumerState<LabBookScreen> {
  final _payKey = ApiClient.newIdempotencyKey();
  late String _mode = widget.tests.first.homeCollection ? 'home' : 'walk_in';
  late DateTime _day = watToday().add(const Duration(days: 1));
  (int, int) _window = _windows.first;
  String? _addressId;
  String? _forId;
  bool _busy = false;
  String? _error;

  DateTime _start((int, int) w) => fromWat(_day.year, _day.month, _day.day, w.$1);
  bool _available((int, int) w) => _start(w).isAfter(DateTime.now().add(const Duration(hours: 1)));

  Future<void> _pickDay() async {
    final today = watToday();
    final picked = await showDatePicker(context: context, initialDate: _day, firstDate: today, lastDate: today.add(const Duration(days: 60)));
    if (picked == null) return;
    setState(() {
      _day = picked;
      if (!_available(_window)) _window = _windows.firstWhere(_available, orElse: () => _windows.last);
    });
  }

  Future<void> _book() async {
    final addresses = ref.read(addressesProvider).value ?? const [];
    final address = addresses.where((x) => x.id == (_addressId ?? addresses.where((x) => x.isDefault).firstOrNull?.id)).firstOrNull;
    if (_mode == 'home' && address == null) return setState(() => _error = 'Choose where we should collect the sample.');
    if (!_available(_window)) return setState(() => _error = 'That time has passed. Choose a later window or another day.');

    setState(() {
      _busy = true;
      _error = null;
    });
    String? bookingId;
    try {
      final created = await ref
          .read(apiClientProvider)
          .post<Map<String, dynamic>>(
            '/lab-bookings',
            body: {
              'labId': widget.tests.first.labId,
              'testIds': [for (final t in widget.tests) t.id],
              'mode': _mode,
              'windowStart': _start(_window).toIso8601String(),
              'windowEnd': fromWat(_day.year, _day.month, _day.day, _window.$2).toIso8601String(),
              'address': _mode == 'home' ? address!.toDelivery() : null,
              if (_forId != null) 'dependantId': _forId,
            },
          );
      bookingId = created['id'] as String;
      ref.invalidate(labBookingsProvider);
      if (!mounted) return;
      await startPayment(context, ref, '/lab-bookings/$bookingId/pay', idempotencyKey: _payKey);
      if (mounted) context.go('/lab-bookings/$bookingId');
    } on ApiException catch (e) {
      if (bookingId != null && mounted) {
        showMessage(context, e.message); // booked but not paid: pay from the booking screen
        context.go('/lab-bookings/$bookingId');
        return;
      }
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final tests = widget.tests;
    final lab = tests.first;
    final total = tests.fold<int>(0, (s, t) => s + t.priceKobo);
    final fasting = tests.map((t) => t.fastingHours).fold<int>(0, (a, b) => a > b ? a : b);
    final addresses = ref.watch(addressesProvider);
    final gap = const SizedBox(height: 20);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Book lab tests'),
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
                    Text(lab.labName, style: context.text.titleMedium),
                    const SizedBox(height: 8),
                    for (final t in tests)
                      Padding(
                        padding: const EdgeInsets.symmetric(vertical: 2),
                        child: Row(
                          children: [
                            Expanded(child: Text(t.name)),
                            Text(naira(t.priceKobo)),
                          ],
                        ),
                      ),
                    const Divider(height: 20),
                    Row(
                      children: [
                        const Expanded(
                          child: Text('Total', style: TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
                        ),
                        Price(total),
                      ],
                    ),
                  ],
                ),
              ),
              if (fasting > 0) ...[
                const SizedBox(height: 12),
                Container(
                  padding: const EdgeInsets.all(14),
                  decoration: BoxDecoration(color: c.warning.withValues(alpha: 0.12), borderRadius: BorderRadius.circular(16)),
                  child: Row(
                    children: [
                      Icon(Icons.no_food_outlined, color: c.warning),
                      const SizedBox(width: 10),
                      Expanded(child: Text('Fast for $fasting hours before your sample is taken. A morning window makes this easier.')),
                    ],
                  ),
                ),
              ],
              gap,
              WhoIsItFor(value: _forId, onChanged: (v) => setState(() => _forId = v), hint: 'The lab sees whose sample it is.'),
              const SectionHeader('Where'),
              SegmentedButton<String>(
                segments: [
                  ButtonSegment(value: 'home', icon: const Icon(Icons.home_outlined), label: const Text('At home'), enabled: lab.homeCollection),
                  const ButtonSegment(value: 'walk_in', icon: Icon(Icons.storefront_outlined), label: Text('At the lab')),
                ],
                selected: {_mode},
                onSelectionChanged: (s) => setState(() => _mode = s.first),
              ),
              if (!lab.homeCollection)
                Padding(
                  padding: const EdgeInsets.only(top: 6),
                  child: Text('This lab does not collect at home.', style: TextStyle(color: c.muted, fontSize: 13)),
                ),
              gap,
              const SectionHeader('When'),
              SurfaceCard(
                padding: EdgeInsets.zero,
                child: ListTile(
                  leading: const Icon(Icons.event_outlined),
                  title: Text(DateFormat('EEEE d MMMM').format(_day)),
                  trailing: const Icon(Icons.edit_calendar_outlined),
                  onTap: _pickDay,
                ),
              ),
              const SizedBox(height: 10),
              Wrap(
                spacing: 8,
                runSpacing: 8,
                children: [
                  for (final w in _windows)
                    ChoiceChip(
                      label: Text('${_hour(w.$1)} – ${_hour(w.$2)}'),
                      selected: _window == w,
                      onSelected: _available(w) ? (_) => setState(() => _window = w) : null,
                    ),
                ],
              ),
              if (_mode == 'home') ...[
                gap,
                const SectionHeader('Collect from'),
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
              ],
              if (_error != null)
                Padding(
                  padding: const EdgeInsets.only(top: 8),
                  child: Text(_error!, style: TextStyle(color: c.danger)),
                ),
              const SizedBox(height: 16),
              FilledButton.icon(
                onPressed: _busy ? null : _book,
                icon: const Icon(Icons.lock_outline_rounded),
                label: Text(_busy ? 'Booking…' : 'Book and pay ${naira(total)}'),
              ),
              const SizedBox(height: 10),
              Text(
                'Results are released to you in the app. Cancel early for a full refund.',
                style: TextStyle(color: c.muted, fontSize: 12),
                textAlign: TextAlign.center,
              ),
            ],
          ),
        ),
      ),
    );
  }

  static String _hour(int h) => DateFormat('h a').format(DateTime(2000, 1, 1, h));
}
