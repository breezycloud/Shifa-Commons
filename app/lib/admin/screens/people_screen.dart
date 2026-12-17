import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/session.dart';
import '../../core/widgets/widgets.dart';
import '../admin_models.dart';
import '../row_card.dart';
import '../admin_providers.dart';
import '../admin_shell.dart';
import '../../core/widgets/actions.dart';

/// Find any account; suspend or reactivate it; give or remove staff roles.
class PeopleScreen extends ConsumerStatefulWidget {
  const PeopleScreen({super.key});

  @override
  ConsumerState<PeopleScreen> createState() => _PeopleScreenState();
}

class _PeopleScreenState extends ConsumerState<PeopleScreen> {
  final _q = TextEditingController();
  String _query = '';
  Timer? _debounce;

  /// Search as the person types, once there is enough to search for and they pause; Enter searches at once.
  void _typed(String v) {
    _debounce?.cancel();
    _debounce = Timer(const Duration(milliseconds: 450), () {
      if (mounted) setState(() => _query = v);
    });
  }

  @override
  void dispose() {
    _debounce?.cancel();
    _q.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final api = ref.read(apiClientProvider);
    final myId = ref.watch(meProvider).value?.id;
    void refresh() => ref.invalidate(userSearchProvider);

    return AdminPage(
      title: 'People',
      subtitle: 'Partner roles (pharmacy, doctor, lab, rider) come from approvals, not from here',
      child: Column(
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(24, 4, 24, 12),
            child: TextField(
              controller: _q,
              textInputAction: TextInputAction.search,
              decoration: const InputDecoration(prefixIcon: Icon(Icons.search_rounded), hintText: 'Phone, email or name (at least 4 characters)'),
              onChanged: _typed,
              onSubmitted: (v) {
                _debounce?.cancel();
                setState(() => _query = v);
              },
            ),
          ),
          Expanded(
            child: _query.trim().length < 4
                ? const MessageView(
                    icon: Icons.manage_accounts_outlined,
                    title: 'Search for an account',
                    body: 'Type at least 4 characters of a phone number, email or name.',
                  )
                : asyncList<StaffUser>(
                    ref.watch(userSearchProvider(_query)),
                    retry: refresh,
                    empty: 'No accounts found',
                    data: (list) => ListView.separated(
                      padding: const EdgeInsets.fromLTRB(24, 0, 24, 32),
                      itemCount: list.length,
                      separatorBuilder: (_, _) => const SizedBox(height: 8),
                      itemBuilder: (_, i) {
                        final u = list[i];
                        final staff = u.roles.where(StaffRoles.grantable.contains).toList();
                        final missing = StaffRoles.grantable.where((r) => !u.roles.contains(r)).toList();
                        return RowCard(
                          title: Text(u.name ?? u.phone ?? u.email ?? u.id),
                          subtitle: Padding(
                            padding: const EdgeInsets.only(top: 4),
                            child: Wrap(
                              spacing: 8,
                              runSpacing: 6,
                              crossAxisAlignment: WrapCrossAlignment.center,
                              children: [
                                if (u.name != null && u.phone != null) Text(u.phone!, style: const TextStyle(fontWeight: FontWeight.w500)),
                                if (u.status != 'active') const StatusPill('Suspended', tone: Tone.bad),
                                for (final r in u.roles.where((r) => !StaffRoles.grantable.contains(r))) StatusPill(r.replaceAll('_', ' ')),
                                for (final r in staff)
                                  InputChip(
                                    label: Text(StaffRoles.label(r)),
                                    onDeleted: u.id == myId && r == StaffRoles.admin
                                        ? null
                                        : () async {
                                            if (!await confirm(
                                              context,
                                              title: 'Remove ${StaffRoles.label(r)}?',
                                              body: 'Takes effect within 15 minutes.',
                                              yes: 'Remove',
                                            )) {
                                              return;
                                            }
                                            if (!context.mounted) return;
                                            await runAction(
                                              context,
                                              () => api.delete<void>('/admin/users/${u.id}/roles/$r'),
                                              'Role removed',
                                              after: refresh,
                                            );
                                          },
                                  ),
                              ],
                            ),
                          ),
                          trailing: Wrap(
                            spacing: 8,
                            children: [
                              if (missing.isNotEmpty && u.status == 'active')
                                PopupMenuButton<String>(
                                  tooltip: 'Give a staff role',
                                  icon: const Icon(Icons.add_moderator_outlined),
                                  onSelected: (r) async {
                                    if (!await confirm(
                                      context,
                                      title: 'Make ${u.name ?? u.phone} ${StaffRoles.label(r).toLowerCase()}?',
                                      body: r == StaffRoles.admin
                                          ? 'Admins can approve partners, refund customers and manage staff.'
                                          : 'They get access when they next sign in.',
                                      yes: 'Give role',
                                    )) {
                                      {
                                        return;
                                      }
                                    }
                                    if (!context.mounted) return;
                                    await runAction(
                                      context,
                                      () => api.post<void>('/admin/users/${u.id}/roles', body: {'role': r}),
                                      'Role given',
                                      after: refresh,
                                    );
                                  },
                                  itemBuilder: (_) => [for (final r in missing) PopupMenuItem(value: r, child: Text(StaffRoles.label(r)))],
                                ),
                              if (u.id != myId)
                                u.status == 'active'
                                    ? OutlinedButton(
                                        style: compactOutlined,
                                        onPressed: () async {
                                          final reason = await askText(
                                            context,
                                            title: 'Suspend this account?',
                                            label: 'Reason (kept in the audit log)',
                                            minLength: 5,
                                            confirm: 'Suspend',
                                          );
                                          if (reason == null || !context.mounted) return;
                                          await runAction(
                                            context,
                                            () => api.post<void>('/admin/users/${u.id}/suspend', body: {'reason': reason}),
                                            'Suspended',
                                            after: refresh,
                                          );
                                        },
                                        child: const Text('Suspend'),
                                      )
                                    : OutlinedButton(
                                        style: compactOutlined,
                                        onPressed: () => runAction(
                                          context,
                                          () => api.post<void>('/admin/users/${u.id}/reactivate'),
                                          'Reactivated',
                                          after: refresh,
                                        ),
                                        child: const Text('Reactivate'),
                                      ),
                            ],
                          ),
                        );
                      },
                    ),
                  ),
          ),
        ],
      ),
    );
  }
}
