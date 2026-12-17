import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'profile_models.dart';
import 'profile_providers.dart';

/// Allergies, conditions, medicines, blood group and genotype. Stored encrypted; only the patient reads it back.
class HealthProfileScreen extends ConsumerStatefulWidget {
  const HealthProfileScreen({super.key});

  @override
  ConsumerState<HealthProfileScreen> createState() => _HealthProfileScreenState();
}

class _HealthProfileScreenState extends ConsumerState<HealthProfileScreen> {
  final _allergies = TextEditingController();
  final _conditions = TextEditingController();
  final _medications = TextEditingController();
  String? _bloodGroup, _genotype;
  bool _loaded = false, _busy = false;
  String? _error;

  @override
  void dispose() {
    for (final c in [_allergies, _conditions, _medications]) {
      c.dispose();
    }
    super.dispose();
  }

  void _fill(HealthProfile p) {
    _loaded = true;
    _allergies.text = p.allergies ?? '';
    _conditions.text = p.conditions ?? '';
    _medications.text = p.medications ?? '';
    _bloodGroup = p.bloodGroup;
    _genotype = p.genotype;
  }

  String? _text(TextEditingController c) => c.text.trim().isEmpty ? null : c.text.trim();

  Future<void> _save() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref
          .read(apiClientProvider)
          .put<void>(
            '/me/health-profile',
            body: HealthProfile(
              allergies: _text(_allergies),
              conditions: _text(_conditions),
              medications: _text(_medications),
              bloodGroup: _bloodGroup,
              genotype: _genotype,
            ).toJson(),
          );
      ref.invalidate(healthProfileProvider);
      if (!mounted) return;
      showMessage(context, 'Saved');
      Navigator.of(context).pop();
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Widget _picker(String label, String? value, List<String> options, ValueChanged<String?> onChanged, Key key) => DropdownButtonFormField<String?>(
    key: key,
    isExpanded: true,
    initialValue: value,
    decoration: InputDecoration(labelText: label),
    items: [
      const DropdownMenuItem<String?>(value: null, child: Text('Not set')),
      for (final o in options) DropdownMenuItem<String?>(value: o, child: Text(o)),
    ],
    onChanged: onChanged,
  );

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final profile = ref.watch(healthProfileProvider);
    if (!_loaded && profile.hasValue) _fill(profile.requireValue);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Health profile'),
      body: profile.when(
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(healthProfileProvider),
        ),
        data: (_) => Center(
          child: ConstrainedBox(
            constraints: const BoxConstraints(maxWidth: 640),
            child: ListView(
              padding: EdgeInsets.fromLTRB(16, 8, 16, 24 + MediaQuery.paddingOf(context).bottom),
              children: [
                SurfaceCard(
                  color: c.primarySoft,
                  child: Row(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Icon(Icons.lock_outline_rounded, color: c.ink),
                      const SizedBox(width: 12),
                      Expanded(
                        child: Text(
                          'Stored encrypted. Only you can read it. The Shifa assistant uses it only if you allow that in Privacy and data.',
                          style: TextStyle(color: c.ink),
                        ),
                      ),
                    ],
                  ),
                ),
                const SizedBox(height: 4),
                Align(
                  alignment: Alignment.centerLeft,
                  child: TextButton(onPressed: () => context.push('/profile/privacy'), child: const Text('Privacy and data')),
                ),
                TextField(
                  key: const Key('allergies'),
                  controller: _allergies,
                  maxLines: 3,
                  maxLength: 2000,
                  decoration: const InputDecoration(labelText: 'Allergies', hintText: 'e.g. Penicillin, peanuts', counterText: ''),
                ),
                const SizedBox(height: 12),
                TextField(
                  key: const Key('conditions'),
                  controller: _conditions,
                  maxLines: 3,
                  maxLength: 2000,
                  decoration: const InputDecoration(labelText: 'Conditions', hintText: 'e.g. Asthma, hypertension', counterText: ''),
                ),
                const SizedBox(height: 12),
                TextField(
                  key: const Key('medications'),
                  controller: _medications,
                  maxLines: 3,
                  maxLength: 2000,
                  decoration: const InputDecoration(labelText: 'Medicines you take now', counterText: ''),
                ),
                const SizedBox(height: 12),
                Row(
                  children: [
                    Expanded(
                      child: _picker(
                        'Blood group',
                        _bloodGroup,
                        HealthProfile.bloodGroups,
                        (v) => setState(() => _bloodGroup = v),
                        const Key('bloodGroup'),
                      ),
                    ),
                    const SizedBox(width: 12),
                    Expanded(
                      child: _picker('Genotype', _genotype, HealthProfile.genotypes, (v) => setState(() => _genotype = v), const Key('genotype')),
                    ),
                  ],
                ),
                if (_error != null) ...[const SizedBox(height: 12), Text(_error!, style: TextStyle(color: c.danger))],
                const SizedBox(height: 20),
                FilledButton(onPressed: _busy ? null : _save, child: Text(_busy ? 'Saving…' : 'Save')),
              ],
            ),
          ),
        ),
      ),
    );
  }
}
