import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/auth/auth_controller.dart';
import '../../core/format.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../partner_models.dart';
import '../partner_providers.dart';

/// The owner adds pharmacists (may approve prescriptions) and staff (orders and stock only).
class StaffScreen extends ConsumerStatefulWidget {
  const StaffScreen({super.key, required this.pharmacyId});
  final String pharmacyId;

  @override
  ConsumerState<StaffScreen> createState() => _StaffScreenState();
}

class _StaffScreenState extends ConsumerState<StaffScreen> {
  bool _busy = false;

  Future<void> _run(Future<void> Function(ApiClient api) action, String done) async {
    setState(() => _busy = true);
    try {
      await action(ref.read(apiClientProvider));
      ref.invalidate(staffProvider(widget.pharmacyId));
      if (mounted) showMessage(context, done);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  /// The API lists a person once per role; the screen shows them once, with all their roles.
  static List<List<StaffMember>> _byPerson(List<StaffMember> members) {
    final people = <String, List<StaffMember>>{};
    for (final m in members) {
      people.putIfAbsent(m.userId, () => []).add(m);
    }
    return people.values.toList();
  }

  Future<void> _add() async {
    final result = await showDialog<(String, String)>(context: context, builder: (_) => const _AddMemberDialog());
    if (result == null) return;
    final (phone, role) = result;
    await _run(
      (api) => api.post<Object?>('/partner/pharmacies/${widget.pharmacyId}/staff', body: {'phone': phone, 'role': role}),
      'Added. They sign in with $phone in this app.',
    );
  }

  Future<void> _remove(List<StaffMember> person) async {
    final m = person.first;
    final sure = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text('Remove ${m.fullName ?? m.phone ?? 'this person'}?'),
        content: const Text('They lose access within 15 minutes, when their current session expires.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Keep')),
          TextButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Remove')),
        ],
      ),
    );
    if (sure == true) {
      await _run((api) async {
        for (final r in person) {
          await api.delete<void>('/partner/pharmacies/${widget.pharmacyId}/staff/${r.userId}/${r.role}');
        }
      }, 'Removed');
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final me = ref.watch(meProvider).value;
    return Scaffold(
      backgroundColor: Colors.transparent,
      floatingActionButton: FloatingActionButton.extended(
        onPressed: _busy ? null : _add,
        icon: const Icon(Icons.person_add_alt_1_outlined),
        label: const Text('Add person'),
      ),
      body: ref
          .watch(staffProvider(widget.pharmacyId))
          .when(
            loading: () => const LoadingView(),
            error: (e, _) => MessageView(
              icon: Icons.wifi_off_rounded,
              title: ApiException.from(e).message,
              actionLabel: 'Try again',
              onAction: () => ref.invalidate(staffProvider(widget.pharmacyId)),
            ),
            data: (members) => ListView(
              padding: const EdgeInsets.fromLTRB(16, 12, 16, 96),
              children: [
                Text('Pharmacists can approve prescriptions. Staff can handle orders and stock.', style: TextStyle(color: c.muted)),
                const SizedBox(height: 12),
                SurfaceCard(
                  padding: EdgeInsets.zero,
                  child: Column(
                    children: [
                      // One row per person: someone who is both owner and pharmacist is listed once.
                      for (final (i, person) in _byPerson(members).indexed) ...[
                        if (i > 0) Divider(height: 1, color: c.line),
                        ListTile(
                          leading: CircleAvatar(
                            backgroundColor: c.primarySoft,
                            child: Icon(Icons.person_outline_rounded, color: c.ink),
                          ),
                          title: Text(person.first.fullName ?? person.first.phone ?? 'Not signed in yet'),
                          subtitle: Text(
                            [
                              person.map((r) => PharmacyRoles.label(r.role)).join(', '),
                              if (person.first.fullName != null && person.first.phone != null) person.first.phone!,
                              'since ${watDate(person.map((r) => r.grantedAt).reduce((a, b) => a.isBefore(b) ? a : b))}',
                            ].join(' · '),
                          ),
                          trailing: person.any((r) => r.role == PharmacyRoles.owner) || person.first.userId == me?.id
                              ? null
                              : IconButton(
                                  tooltip: 'Remove',
                                  onPressed: _busy ? null : () => _remove(person),
                                  icon: const Icon(Icons.person_remove_outlined),
                                ),
                        ),
                      ],
                    ],
                  ),
                ),
              ],
            ),
          ),
    );
  }
}

class _AddMemberDialog extends StatefulWidget {
  const _AddMemberDialog();

  @override
  State<_AddMemberDialog> createState() => _AddMemberDialogState();
}

class _AddMemberDialogState extends State<_AddMemberDialog> {
  final _phone = TextEditingController();
  String _role = PharmacyRoles.staff;

  @override
  void dispose() {
    _phone.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final normalised = normaliseNigerianPhone(_phone.text);
    return AlertDialog(
      title: const Text('Add a person'),
      content: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          TextField(
            controller: _phone,
            autofocus: true,
            keyboardType: TextInputType.phone,
            decoration: InputDecoration(
              labelText: 'Their mobile number',
              hintText: '0803 123 4567',
              errorText: _phone.text.isNotEmpty && normalised == null ? 'Enter a Nigerian mobile number' : null,
            ),
            onChanged: (_) => setState(() {}),
          ),
          const SizedBox(height: 12),
          RadioGroup<String>(
            groupValue: _role,
            onChanged: (v) => setState(() => _role = v ?? _role),
            child: const Column(
              children: [
                RadioListTile<String>(value: PharmacyRoles.pharmacist, title: Text('Pharmacist'), subtitle: Text('Licensed: approves prescriptions')),
                RadioListTile<String>(value: PharmacyRoles.staff, title: Text('Staff'), subtitle: Text('Orders and stock')),
              ],
            ),
          ),
        ],
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel')),
        FilledButton(
          style: compactButton,
          onPressed: normalised == null ? null : () => Navigator.pop(context, (normalised, _role)),
          child: const Text('Add'),
        ),
      ],
    );
  }
}
