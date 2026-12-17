import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/actions.dart';
import '../../core/widgets/widgets.dart';
import 'profile_models.dart';
import 'profile_providers.dart';

/// The people a patient orders and books for: children, parents, a partner.
class DependantsScreen extends ConsumerWidget {
  const DependantsScreen({super.key});

  static const relationships = ['Child', 'Spouse or partner', 'Parent', 'Sibling', 'Other'];

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final list = ref.watch(dependantsProvider);
    return Scaffold(
      appBar: const KoraAppBar(title: 'People you care for'),
      floatingActionButton: FloatingActionButton.extended(
        onPressed: () => _add(context),
        icon: const Icon(Icons.person_add_alt_1_rounded),
        label: const Text('Add person'),
      ),
      body: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 640),
          child: list.when(
            skipLoadingOnRefresh: true,
            loading: () => const LoadingView(),
            error: (e, _) => MessageView(
              icon: Icons.wifi_off_rounded,
              title: ApiException.from(e).message,
              actionLabel: 'Try again',
              onAction: () => ref.invalidate(dependantsProvider),
            ),
            data: (people) => people.isEmpty
                ? const MessageView(
                    icon: Icons.family_restroom_outlined,
                    title: 'Nobody added yet. Add a child or parent to keep their details with yours.',
                  )
                : ListView(
                    padding: EdgeInsets.fromLTRB(16, 8, 16, 96 + MediaQuery.paddingOf(context).bottom),
                    children: [
                      for (final p in people)
                        Padding(
                          padding: const EdgeInsets.only(bottom: 10),
                          child: SurfaceCard(
                            child: Row(
                              children: [
                                CircleAvatar(
                                  backgroundColor: c.primarySoft,
                                  child: Text(
                                    p.fullName.characters.first.toUpperCase(),
                                    style: TextStyle(color: c.ink, fontWeight: FontWeight.w700),
                                  ),
                                ),
                                const SizedBox(width: 14),
                                Expanded(
                                  child: Column(
                                    crossAxisAlignment: CrossAxisAlignment.start,
                                    children: [
                                      Text(p.fullName, style: context.text.titleSmall),
                                      Text(
                                        [p.relationship, if (p.dateOfBirth != null) 'born ${p.dateOfBirth}'].join(' · '),
                                        style: TextStyle(color: c.muted),
                                      ),
                                    ],
                                  ),
                                ),
                                IconButton(
                                  tooltip: 'Remove ${p.fullName}',
                                  icon: const Icon(Icons.delete_outline_rounded),
                                  onPressed: () async {
                                    if (!await confirm(
                                      context,
                                      title: 'Remove ${p.fullName}?',
                                      body: 'They are taken off your list. This does not affect any past order or consult.',
                                      yes: 'Remove',
                                    )) {
                                      return;
                                    }
                                    if (!context.mounted) return;
                                    await runAction(
                                      context,
                                      () => ref.read(apiClientProvider).delete<void>('/me/dependants/${p.id}'),
                                      'Removed',
                                      after: () => ref.invalidate(dependantsProvider),
                                    );
                                  },
                                ),
                              ],
                            ),
                          ),
                        ),
                    ],
                  ),
          ),
        ),
      ),
    );
  }

  Future<void> _add(BuildContext context) => showModalBottomSheet<void>(
    useRootNavigator: true,
    context: context,
    isScrollControlled: true,
    backgroundColor: context.colors.canvas,
    shape: const RoundedRectangleBorder(borderRadius: BorderRadius.vertical(top: Radius.circular(32))),
    builder: (_) => const _AddDependant(),
  );
}

class _AddDependant extends ConsumerStatefulWidget {
  const _AddDependant();

  @override
  ConsumerState<_AddDependant> createState() => _AddDependantState();
}

class _AddDependantState extends ConsumerState<_AddDependant> {
  final _name = TextEditingController();
  String _relationship = DependantsScreen.relationships.first;
  String? _dob, _sex;
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _name.dispose();
    super.dispose();
  }

  Future<void> _pickDob() async {
    final now = DateTime.now();
    final picked = await showDatePicker(
      context: context,
      initialDate: _dob == null ? DateTime(now.year - 8) : DateTime.parse(_dob!),
      firstDate: DateTime(1900),
      lastDate: now,
      helpText: 'Date of birth',
    );
    if (picked != null) setState(() => _dob = isoDate(picked));
  }

  Future<void> _save() async {
    if (_name.text.trim().isEmpty) {
      setState(() => _error = 'Enter their full name.');
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref
          .read(apiClientProvider)
          .post<Map<String, dynamic>>(
            '/me/dependants',
            body: {'fullName': _name.text.trim(), 'relationship': _relationship, 'dateOfBirth': _dob, 'sex': _sex},
          );
      ref.invalidate(dependantsProvider);
      if (mounted) Navigator.of(context).pop();
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return SingleChildScrollView(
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
          Text('Add a person', style: context.text.titleLarge),
          const SizedBox(height: 16),
          TextField(
            key: const Key('dependantName'),
            controller: _name,
            textCapitalization: TextCapitalization.words,
            maxLength: 120,
            decoration: const InputDecoration(labelText: 'Full name', counterText: ''),
          ),
          const SizedBox(height: 10),
          DropdownButtonFormField<String>(
            key: const Key('relationship'),
            isExpanded: true,
            initialValue: _relationship,
            decoration: const InputDecoration(labelText: 'Relationship'),
            items: [for (final r in DependantsScreen.relationships) DropdownMenuItem(value: r, child: Text(r))],
            onChanged: (v) => setState(() => _relationship = v ?? _relationship),
          ),
          const SizedBox(height: 10),
          InkWell(
            key: const Key('dependantDob'),
            onTap: _pickDob,
            child: InputDecorator(
              decoration: const InputDecoration(labelText: 'Date of birth (optional)', suffixIcon: Icon(Icons.calendar_today_outlined)),
              child: Text(_dob ?? 'Not set', style: TextStyle(color: _dob == null ? c.muted : c.ink)),
            ),
          ),
          const SizedBox(height: 12),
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
          if (_error != null)
            Padding(
              padding: const EdgeInsets.only(top: 10),
              child: Text(_error!, style: TextStyle(color: c.danger)),
            ),
          const SizedBox(height: 16),
          FilledButton(onPressed: _busy ? null : _save, child: Text(_busy ? 'Saving…' : 'Add')),
        ],
      ),
    );
  }
}
