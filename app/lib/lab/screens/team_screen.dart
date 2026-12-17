import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/auth/auth_controller.dart';
import '../../core/format.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/actions.dart';
import '../../core/widgets/widgets.dart';
import '../../partner/partner_models.dart';
import '../lab_providers.dart';

/// The owner adds staff and sample collectors by phone number. They sign in to this app with that number.
class TeamScreen extends ConsumerStatefulWidget {
  const TeamScreen({super.key, required this.labId});
  final String labId;

  @override
  ConsumerState<TeamScreen> createState() => _TeamScreenState();
}

class _TeamScreenState extends ConsumerState<TeamScreen> {
  bool _busy = false;

  Future<void> _add() async {
    final raw = await askText(
      context,
      title: 'Add a person',
      label: 'Their phone number',
      hint: '0803 123 4567',
      minLength: 10,
      maxLength: 16,
      confirm: 'Add',
    );
    if (raw == null || !mounted) return;
    final phone = normaliseNigerianPhone(raw);
    if (phone == null) {
      showMessage(context, 'Enter a Nigerian mobile number.');
      return;
    }
    setState(() => _busy = true);
    await runAction(
      context,
      () => ref.read(apiClientProvider).post<Object?>('/partner/labs/${widget.labId}/staff', body: {'phone': phone}),
      'Added. They sign in with $phone in this app.',
      after: () => ref.invalidate(labStaffProvider(widget.labId)),
    );
    if (mounted) setState(() => _busy = false);
  }

  Future<void> _remove(StaffMember m) async {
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
    if (sure != true || !mounted) return;
    setState(() => _busy = true);
    await runAction(
      context,
      () => ref.read(apiClientProvider).delete<void>('/partner/labs/${widget.labId}/staff/${m.userId}'),
      'Removed',
      after: () => ref.invalidate(labStaffProvider(widget.labId)),
    );
    if (mounted) setState(() => _busy = false);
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
          .watch(labStaffProvider(widget.labId))
          .when(
            loading: () => const LoadingView(),
            error: (e, _) => MessageView(
              icon: Icons.wifi_off_rounded,
              title: ApiException.from(e).message,
              actionLabel: 'Try again',
              onAction: () => ref.invalidate(labStaffProvider(widget.labId)),
            ),
            data: (members) => ListView(
              padding: const EdgeInsets.fromLTRB(16, 12, 16, 96),
              children: [
                Text(
                  'Everyone here can handle bookings and upload results. Home collections can be assigned to any of them.',
                  style: TextStyle(color: c.muted),
                ),
                const SizedBox(height: 12),
                SurfaceCard(
                  padding: EdgeInsets.zero,
                  child: Column(
                    children: [
                      for (final (i, m) in members.indexed) ...[
                        if (i > 0) Divider(height: 1, color: c.line),
                        ListTile(
                          leading: CircleAvatar(
                            backgroundColor: c.primarySoft,
                            child: Icon(Icons.person_outline_rounded, color: c.ink),
                          ),
                          title: Text(m.fullName ?? m.phone ?? 'Not signed in yet'),
                          subtitle: Text([if (m.fullName != null && m.phone != null) m.phone!, 'since ${watDate(m.grantedAt)}'].join(' · ')),
                          trailing: m.userId == me?.id
                              ? null
                              : IconButton(
                                  tooltip: 'Remove',
                                  onPressed: _busy ? null : () => _remove(m),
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
