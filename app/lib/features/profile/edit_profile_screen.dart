import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'profile_models.dart';

/// Name, email, date of birth and sex: what pharmacists and doctors see next to an order or consult.
class EditProfileScreen extends ConsumerStatefulWidget {
  const EditProfileScreen({super.key});

  @override
  ConsumerState<EditProfileScreen> createState() => _EditProfileScreenState();
}

class _EditProfileScreenState extends ConsumerState<EditProfileScreen> {
  final _form = GlobalKey<FormState>();
  final _name = TextEditingController();
  final _email = TextEditingController();
  String? _dob, _sex;
  bool _loaded = false, _busy = false;
  String? _error;

  static final _emailShape = RegExp(r'^[^@\s]+@[^@\s]+\.[^@\s]+$');

  @override
  void dispose() {
    _name.dispose();
    _email.dispose();
    super.dispose();
  }

  void _fill(Me m) {
    _loaded = true;
    _name.text = m.fullName ?? '';
    _email.text = m.email ?? '';
    _dob = m.dateOfBirth;
    _sex = m.sex;
  }

  Future<void> _pickDob() async {
    final now = DateTime.now();
    final picked = await showDatePicker(
      context: context,
      initialDate: _dob == null ? DateTime(now.year - 30) : DateTime.parse(_dob!),
      firstDate: DateTime(1900),
      lastDate: now.subtract(const Duration(days: 1)),
      helpText: 'Date of birth',
    );
    if (picked != null) setState(() => _dob = isoDate(picked));
  }

  Future<void> _save() async {
    if (!_form.currentState!.validate()) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref
          .read(apiClientProvider)
          .put<void>(
            '/me',
            body: {
              'fullName': _name.text.trim().isEmpty ? null : _name.text.trim(),
              'email': _email.text.trim().isEmpty ? null : _email.text.trim(),
              'dateOfBirth': _dob,
              'sex': _sex,
            },
          );
      ref.invalidate(meProvider);
      if (!mounted) return;
      showMessage(context, 'Saved');
      Navigator.of(context).pop();
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final me = ref.watch(meProvider);
    if (!_loaded && me.hasValue) _fill(me.requireValue);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Your details'),
      body: me.when(
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(meProvider),
        ),
        data: (m) => Center(
          child: ConstrainedBox(
            constraints: const BoxConstraints(maxWidth: 640),
            child: Form(
              key: _form,
              child: ListView(
                padding: EdgeInsets.fromLTRB(16, 8, 16, 24 + MediaQuery.paddingOf(context).bottom),
                children: [
                  Text('Pharmacists and doctors see your name with your orders and consults.', style: TextStyle(color: c.muted)),
                  const SizedBox(height: 16),
                  TextFormField(
                    key: const Key('name'),
                    controller: _name,
                    textCapitalization: TextCapitalization.words,
                    maxLength: 120,
                    decoration: const InputDecoration(labelText: 'Full name', counterText: ''),
                  ),
                  const SizedBox(height: 12),
                  TextFormField(
                    key: const Key('email'),
                    controller: _email,
                    keyboardType: TextInputType.emailAddress,
                    autofillHints: const [AutofillHints.email],
                    decoration: const InputDecoration(labelText: 'Email (optional)'),
                    validator: (v) => v == null || v.trim().isEmpty || _emailShape.hasMatch(v.trim()) ? null : 'Enter a valid email address',
                  ),
                  const SizedBox(height: 12),
                  InkWell(
                    key: const Key('dob'),
                    onTap: _pickDob,
                    child: InputDecorator(
                      decoration: const InputDecoration(labelText: 'Date of birth', suffixIcon: Icon(Icons.calendar_today_outlined)),
                      child: Text(_dob ?? 'Not set', style: TextStyle(color: _dob == null ? c.muted : c.ink)),
                    ),
                  ),
                  const SizedBox(height: 16),
                  Text('Sex', style: context.text.titleSmall),
                  const SizedBox(height: 8),
                  SegmentedButton<String>(
                    emptySelectionAllowed: true,
                    showSelectedIcon: false,
                    segments: const [
                      ButtonSegment(value: 'F', label: Text('Female')),
                      ButtonSegment(value: 'M', label: Text('Male')),
                      ButtonSegment(value: 'X', label: Text('Other')),
                    ],
                    selected: {?_sex},
                    onSelectionChanged: (s) => setState(() => _sex = s.isEmpty ? null : s.first),
                  ),
                  const SizedBox(height: 6),
                  Text('Your phone number, ${m.phone ?? ''}, is how you sign in and cannot be changed here.', style: TextStyle(color: c.muted)),
                  if (_error != null) ...[const SizedBox(height: 12), Text(_error!, style: TextStyle(color: c.danger))],
                  const SizedBox(height: 20),
                  FilledButton(onPressed: _busy ? null : _save, child: Text(_busy ? 'Saving…' : 'Save')),
                ],
              ),
            ),
          ),
        ),
      ),
    );
  }
}
