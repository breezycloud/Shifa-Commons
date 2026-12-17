import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:geolocator/geolocator.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/location.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';

/// Adds a delivery address pinned to the device's current location (riders navigate to the pin;
/// the landmark helps at the gate, as Abuja addresses often need).
Future<Address?> showAddAddressSheet(BuildContext context) => showModalBottomSheet<Address>(
  useRootNavigator: true,
  context: context,
  isScrollControlled: true,
  backgroundColor: context.colors.canvas,
  shape: const RoundedRectangleBorder(borderRadius: BorderRadius.vertical(top: Radius.circular(32))),
  builder: (_) => const _AddAddress(),
);

class _AddAddress extends ConsumerStatefulWidget {
  const _AddAddress();

  @override
  ConsumerState<_AddAddress> createState() => _AddAddressState();
}

class _AddAddressState extends ConsumerState<_AddAddress> {
  final _label = TextEditingController(text: 'Home');
  final _line = TextEditingController();
  final _landmark = TextEditingController();
  final _area = TextEditingController();
  Position? _pin;
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    for (final c in [_label, _line, _landmark, _area]) {
      c.dispose();
    }
    super.dispose();
  }

  Future<void> _locate() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final pos = await currentPosition(why: 'so the rider can find you');
      setState(() => _pin = pos);
    } on LocationUnavailable catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _save() async {
    if (_line.text.trim().isEmpty || _pin == null) {
      setState(() => _error = _pin == null ? 'Pin your location first.' : 'Enter the street address.');
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final res = await ref
          .read(apiClientProvider)
          .post<Map<String, dynamic>>(
            '/me/addresses',
            body: {
              'label': _label.text.trim().isEmpty ? 'Home' : _label.text.trim(),
              'line1': _line.text.trim(),
              'landmark': _landmark.text.trim().isEmpty ? null : _landmark.text.trim(),
              'area': _area.text.trim().isEmpty ? null : _area.text.trim(),
              'lat': _pin!.latitude,
              'lng': _pin!.longitude,
              'isDefault': (ref.read(addressesProvider).value ?? const []).isEmpty,
            },
          );
      ref.invalidate(addressesProvider);
      if (mounted) Navigator.of(context).pop(Address.fromJson(res));
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Padding(
      padding: EdgeInsets.fromLTRB(20, 16, 20, 20 + MediaQuery.viewInsetsOf(context).bottom),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Center(
            child: Container(
              width: 44,
              height: 5,
              decoration: BoxDecoration(color: c.line, borderRadius: BorderRadius.circular(9)),
            ),
          ),
          const SizedBox(height: 16),
          Text('New delivery address', style: context.text.titleLarge),
          const SizedBox(height: 16),
          OutlinedButton.icon(
            onPressed: _busy ? null : _locate,
            icon: Icon(_pin == null ? Icons.my_location_rounded : Icons.check_circle_rounded, color: _pin == null ? c.ink : c.success),
            label: Text(_pin == null ? 'Use my current location' : 'Location pinned (±${_pin!.accuracy.round()} m)'),
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _line,
            decoration: const InputDecoration(hintText: 'Street address, e.g. Plot 14, Adetokunbo Ademola Cres'),
          ),
          const SizedBox(height: 10),
          TextField(
            controller: _landmark,
            decoration: const InputDecoration(hintText: 'Landmark, e.g. opposite Sheraton'),
          ),
          const SizedBox(height: 10),
          Row(
            children: [
              Expanded(
                child: TextField(
                  controller: _area,
                  decoration: const InputDecoration(hintText: 'Area, e.g. Wuse II'),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: TextField(
                  controller: _label,
                  decoration: const InputDecoration(hintText: 'Label'),
                ),
              ),
            ],
          ),
          if (_error != null)
            Padding(
              padding: const EdgeInsets.only(top: 10),
              child: Text(_error!, style: TextStyle(color: c.danger)),
            ),
          const SizedBox(height: 16),
          FilledButton(onPressed: _busy ? null : _save, child: const Text('Save address')),
        ],
      ),
    );
  }
}
