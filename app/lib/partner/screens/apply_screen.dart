import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:geolocator/geolocator.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/auth/auth_controller.dart';
import '../../core/location.dart';
import '../../core/theme/tokens.dart';
import '../../core/onboarding/application_screen.dart';
import '../../core/widgets/widgets.dart';
import '../partner_providers.dart';

/// Application to list a pharmacy. An admin checks CAC, the PCN premises licence and the
/// superintendent pharmacist before it goes live.
class ApplyScreen extends ConsumerStatefulWidget {
  const ApplyScreen({super.key, this.editId});

  /// Set to correct an application that was sent back, instead of making a new one.
  final String? editId;

  @override
  ConsumerState<ApplyScreen> createState() => _ApplyScreenState();
}

class _ApplyScreenState extends ConsumerState<ApplyScreen> {
  final _form = GlobalKey<FormState>();
  final _name = TextEditingController();
  final _cac = TextEditingController();
  final _pcn = TextEditingController();
  final _supt = TextEditingController();
  final _suptPcn = TextEditingController();
  final _phone = TextEditingController();
  final _address = TextEditingController();
  final _area = TextEditingController();
  bool _open24h = false;
  Position? _pin;
  bool _busy = false, _locating = false;
  String? _error;
  Map<String, String> _fieldErrors = const {};

  bool get _editing => widget.editId != null;

  @override
  void initState() {
    super.initState();
    if (_editing) _prefill();
  }

  Future<void> _prefill() async {
    try {
      final j = await ref.read(apiClientProvider).get<Map<String, dynamic>>('/partner/pharmacies/${widget.editId}/application');
      if (!mounted) return;
      setState(() {
        _name.text = j['name'] as String;
        _cac.text = j['cacNumber'] as String;
        _pcn.text = j['pcnPremisesLicence'] as String;
        _supt.text = j['superintendentName'] as String;
        _suptPcn.text = j['superintendentPcnNo'] as String;
        _phone.text = j['phone'] as String;
        _address.text = j['addressLine'] as String;
        _area.text = (j['area'] as String?) ?? '';
        _open24h = j['isOpen24h'] as bool;
        _pin = _positionAt((j['lat'] as num).toDouble(), (j['lng'] as num).toDouble());
      });
    } on ApiException catch (e) {
      if (mounted) setState(() => _error = e.message);
    }
  }

  @override
  void dispose() {
    for (final c in [_name, _cac, _pcn, _supt, _suptPcn, _phone, _address, _area]) {
      c.dispose();
    }
    super.dispose();
  }

  Future<void> _locate() async {
    setState(() => _locating = true);
    try {
      final pos = await currentPosition(why: 'so patients nearby can find the pharmacy');
      setState(() => _pin = pos);
    } on LocationUnavailable catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _locating = false);
    }
  }

  Future<void> _submit() async {
    if (!_form.currentState!.validate()) return;
    if (_pin == null) return setState(() => _error = 'Pin the pharmacy location: stand inside the pharmacy and tap "Use my location".');
    setState(() {
      _busy = true;
      _error = null;
      _fieldErrors = const {};
    });
    try {
      final body = <String, Object?>{
              'name': _name.text.trim(),
              'cacNumber': _cac.text.trim().toUpperCase().replaceAll(' ', ''),
              'pcnPremisesLicence': _pcn.text.trim(),
              'superintendentName': _supt.text.trim(),
              'superintendentPcnNo': _suptPcn.text.trim(),
              'phone': normaliseNigerianPhone(_phone.text),
              'addressLine': _address.text.trim(),
              'area': _area.text.trim().isEmpty ? null : _area.text.trim(),
              'lat': _pin!.latitude,
              'lng': _pin!.longitude,
              'isOpen24h': _open24h,
      };
      final api = ref.read(apiClientProvider);
      final Object? res = _editing ? await api.put<Object?>('/partner/pharmacies/${widget.editId}/application', body: body) : await api.post<Object?>('/partner/pharmacies', body: body);
      ref.invalidate(myPharmaciesProvider);
      if (_editing) {
        if (!mounted) return;
        showMessage(context, 'Details saved. Send the application back for review when you are ready.');
        Navigator.of(context).pop();
        return;
      }
      ref.read(justAppliedProvider.notifier).set(applicationIdOf(res));
      if (!mounted) return;
      showMessage(context, 'Application sent. Next, send your documents so a reviewer can start.');
      context.go('/');
    } on ApiException catch (e) {
      setState(() {
        _error = e.message;
        _fieldErrors = {for (final f in e.fieldErrors.entries) f.key.toLowerCase(): f.value.first};
      });
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Widget _field(TextEditingController c, String label, String apiName, {String? hint, String? Function(String)? check, TextInputType? keyboard}) =>
      Padding(
        padding: const EdgeInsets.only(bottom: 12),
        child: TextFormField(
          controller: c,
          keyboardType: keyboard,
          decoration: InputDecoration(labelText: label, hintText: hint, errorText: _fieldErrors[apiName.toLowerCase()]),
          validator: (v) {
            final t = (v ?? '').trim();
            if (check == null) return null;
            return check(t);
          },
        ),
      );

  static String? _required(String v) => v.isEmpty ? 'Required' : null;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Scaffold(
      appBar: KoraAppBar(title: _editing ? 'Fix your application' : 'List your pharmacy'),
      body: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 560),
          child: Form(
            key: _form,
            child: ListView(
              padding: const EdgeInsets.fromLTRB(16, 8, 16, 32),
              children: [
                Text(
                  'Use the details exactly as they appear on your certificates. We check them with CAC and PCN.',
                  style: TextStyle(color: c.muted),
                ),
                const SizedBox(height: 16),
                const SectionHeader('Pharmacy'),
                const SizedBox(height: 10),
                _field(_name, 'Pharmacy name', 'Name', check: _required),
                _field(
                  _cac,
                  'CAC registration number',
                  'CacNumber',
                  hint: 'RC1234567 or BN1234567',
                  check: (v) =>
                      RegExp(r'^(RC|BN)\d{5,8}$').hasMatch(v.toUpperCase().replaceAll(' ', '')) ? null : 'Use the CAC number, e.g. RC1234567.',
                ),
                _field(_pcn, 'PCN premises licence number', 'PcnPremisesLicence', check: _required),
                _field(
                  _phone,
                  'Pharmacy phone',
                  'Phone',
                  hint: '0803 123 4567',
                  keyboard: TextInputType.phone,
                  check: (v) => normaliseNigerianPhone(v) == null ? 'Enter a Nigerian mobile number.' : null,
                ),
                SwitchListTile(
                  contentPadding: EdgeInsets.zero,
                  title: const Text('Open 24 hours'),
                  value: _open24h,
                  onChanged: (v) => setState(() => _open24h = v),
                ),
                const SizedBox(height: 8),
                const SectionHeader('Superintendent pharmacist'),
                const SizedBox(height: 10),
                _field(_supt, 'Full name', 'SuperintendentName', check: _required),
                _field(_suptPcn, 'PCN registration number', 'SuperintendentPcnNo', check: _required),
                const SizedBox(height: 8),
                const SectionHeader('Location'),
                const SizedBox(height: 10),
                _field(_address, 'Street address', 'AddressLine', hint: 'e.g. 12 Aminu Kano Crescent', check: _required),
                _field(_area, 'Area (optional)', 'Area', hint: 'e.g. Wuse II'),
                SurfaceCard(
                  padding: EdgeInsets.zero,
                  child: ListTile(
                    leading: Icon(
                      _pin == null ? Icons.location_searching_rounded : Icons.location_on_rounded,
                      color: _pin == null ? c.muted : c.success,
                    ),
                    title: Text(_pin == null ? 'Pin the pharmacy on the map' : 'Location pinned'),
                    subtitle: Text(
                      _pin == null
                          ? 'Stand inside the pharmacy and use your location.'
                          : '${_pin!.latitude.toStringAsFixed(5)}, ${_pin!.longitude.toStringAsFixed(5)} (±${_pin!.accuracy.round()} m)',
                    ),
                    trailing: TextButton(onPressed: _locating ? null : _locate, child: Text(_locating ? 'Locating…' : 'Use my location')),
                  ),
                ),
                if (_error != null)
                  Padding(
                    padding: const EdgeInsets.only(top: 12),
                    child: Text(_error!, style: TextStyle(color: c.danger)),
                  ),
                const SizedBox(height: 20),
                FilledButton(onPressed: _busy ? null : _submit, child: Text(_busy ? (_editing ? 'Saving…' : 'Sending…') : (_editing ? 'Save changes' : 'Send application'))),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

Position _positionAt(double lat, double lng) =>
    Position(longitude: lng, latitude: lat, timestamp: DateTime.now(), accuracy: 0, altitude: 0, altitudeAccuracy: 0, heading: 0, headingAccuracy: 0, speed: 0, speedAccuracy: 0);
