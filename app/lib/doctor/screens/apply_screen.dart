import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/theme/tokens.dart';
import '../../core/onboarding/application_screen.dart';
import '../../core/widgets/widgets.dart';
import '../doctor_providers.dart';

/// Application to consult on the platform. An admin checks the MDCN folio before patients can book.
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
  final _specialty = TextEditingController();
  final _folio = TextEditingController();
  final _facility = TextEditingController();
  final _languages = TextEditingController(text: 'English');
  final _fee = TextEditingController();
  final _bio = TextEditingController();
  bool _busy = false;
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
      final j = await ref.read(apiClientProvider).get<Map<String, dynamic>>('/partner/doctors/${widget.editId}/application');
      if (!mounted) return;
      setState(() {
        _name.text = j['fullName'] as String;
        _specialty.text = j['specialty'] as String;
        _folio.text = j['mdcnFolio'] as String;
        _facility.text = (j['facility'] as String?) ?? '';
        _languages.text = [for (final l in (j['languages'] as List)) l as String].join(', ');
        _fee.text = '${(j['feeKobo'] as num).toInt() ~/ 100}';
        _bio.text = (j['bio'] as String?) ?? '';
      });
    } on ApiException catch (e) {
      if (mounted) setState(() => _error = e.message);
    }
  }

  @override
  void dispose() {
    for (final c in [_name, _specialty, _folio, _facility, _languages, _fee, _bio]) {
      c.dispose();
    }
    super.dispose();
  }

  /// "English, Hausa" to a clean list.
  List<String> get _languageList => [
    for (final l in _languages.text.split(RegExp(r'[,;]')))
      if (l.trim().isNotEmpty) l.trim(),
  ];

  Future<void> _submit() async {
    if (!_form.currentState!.validate()) return;
    setState(() {
      _busy = true;
      _error = null;
      _fieldErrors = const {};
    });
    try {
      final body = <String, Object?>{
              'fullName': _name.text.trim(),
              'specialty': _specialty.text.trim(),
              'mdcnFolio': _folio.text.trim(),
              'facility': _facility.text.trim().isEmpty ? null : _facility.text.trim(),
              'languages': _languageList,
              'feeKobo': (double.parse(_fee.text.trim().replaceAll(',', '')) * 100).round(),
              'bio': _bio.text.trim().isEmpty ? null : _bio.text.trim(),
      };
      final api = ref.read(apiClientProvider);
      final Object? res = _editing ? await api.put<Object?>('/partner/doctors/${widget.editId}/application', body: body) : await api.post<Object?>('/partner/doctors', body: body);
      ref.invalidate(myDoctorsProvider);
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

  Widget _field(
    TextEditingController c,
    String label,
    String apiName, {
    String? hint,
    String? Function(String)? check,
    TextInputType? keyboard,
    int maxLines = 1,
  }) => Padding(
    padding: const EdgeInsets.only(bottom: 12),
    child: TextFormField(
      controller: c,
      keyboardType: keyboard,
      maxLines: maxLines,
      decoration: InputDecoration(labelText: label, hintText: hint, errorText: _fieldErrors[apiName.toLowerCase()]),
      validator: (v) => check?.call((v ?? '').trim()),
    ),
  );

  static String? _required(String v) => v.isEmpty ? 'Required' : null;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Scaffold(
      appBar: KoraAppBar(title: _editing ? 'Fix your application' : 'Apply as a doctor'),
      body: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 560),
          child: Form(
            key: _form,
            child: ListView(
              padding: const EdgeInsets.fromLTRB(16, 8, 16, 32),
              children: [
                Text('Use the name and folio number exactly as they appear on the MDCN register.', style: TextStyle(color: c.muted)),
                const SizedBox(height: 16),
                const SectionHeader('You'),
                const SizedBox(height: 10),
                _field(_name, 'Full name', 'FullName', hint: 'Dr. Ngozi Eze', check: _required),
                _field(_specialty, 'Specialty', 'Specialty', hint: 'e.g. General practice', check: _required),
                _field(_folio, 'MDCN folio number', 'MdcnFolio', check: _required),
                _field(_facility, 'Hospital or clinic (optional)', 'Facility'),
                const SizedBox(height: 8),
                const SectionHeader('Consults'),
                const SizedBox(height: 10),
                _field(
                  _languages,
                  'Languages you consult in',
                  'Languages',
                  hint: 'English, Hausa',
                  check: (v) => v.isEmpty ? 'Add at least one language.' : null,
                ),
                _field(
                  _fee,
                  'Fee per consult (₦)',
                  'FeeKobo',
                  hint: '8000',
                  keyboard: const TextInputType.numberWithOptions(decimal: true),
                  check: (v) {
                    final n = double.tryParse(v.replaceAll(',', ''));
                    return n == null || n < 0 || n > 500000 ? 'Enter an amount up to ₦500,000.' : null;
                  },
                ),
                _field(_bio, 'About you (optional)', 'Bio', maxLines: 4),
                if (_error != null)
                  Padding(
                    padding: const EdgeInsets.only(top: 4),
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
