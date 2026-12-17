import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/auth/auth_controller.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/onboarding/documents.dart';
import '../../core/widgets/widgets.dart';
import '../admin_models.dart';
import '../row_card.dart';
import '../admin_providers.dart';
import '../admin_shell.dart';
import '../../core/widgets/actions.dart';

/// In-house riders: register vetted riders by phone; suspend when needed.
class RidersScreen extends ConsumerWidget {
  const RidersScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final api = ref.read(apiClientProvider);
    void refresh() => ref.invalidate(ridersProvider);
    return AdminPage(
      title: 'Riders',
      subtitle: 'Riders sign in to the rider app with the number you register. Tap a rider to see the documents they sent.',
      actions: [
        FilledButton.icon(
          style: compactButton,
          onPressed: () async {
            final r = await showDialog<Map<String, Object?>>(context: context, builder: (_) => const _RegisterRider());
            if (r == null || !context.mounted) return;
            await runAction(context, () => api.post<Object?>('/admin/riders', body: r), 'Registered. They can sign in now.', after: refresh);
          },
          icon: const Icon(Icons.person_add_alt_1_outlined),
          label: const Text('Register rider'),
        ),
      ],
      child: asyncList<RiderRow>(
        ref.watch(ridersProvider),
        retry: refresh,
        empty: 'No riders yet',
        data: (list) => ListView.separated(
          padding: const EdgeInsets.fromLTRB(24, 8, 24, 32),
          itemCount: list.length,
          separatorBuilder: (_, _) => const SizedBox(height: 8),
          itemBuilder: (_, i) {
            final r = list[i];
            return RowCard(
              onTap: () => showDialog<void>(
                context: context,
                builder: (ctx) => AlertDialog(
                  title: Text('${r.name ?? r.phone ?? 'Rider'}: documents'),
                  content: SizedBox(
                    width: 480,
                    child: SingleChildScrollView(
                      child: DocumentsPanel(adminOwnerKind: 'rider', adminOwnerId: r.userId),
                    ),
                  ),
                  actions: [TextButton(onPressed: () => Navigator.pop(ctx), child: const Text('Close'))],
                ),
              ),
              leading: Icon(Icons.circle, size: 12, color: r.status != 'active' ? c.danger : (r.online ? c.success : c.muted)),
              title: Text(r.name ?? r.phone ?? 'Rider'),
              subtitle: Text(
                [
                  if (r.name != null && r.phone != null) r.phone!,
                  r.vehicle,
                  if (r.plate != null) r.plate!,
                  if (r.coldChain) 'Cold box',
                  r.status != 'active' ? 'Suspended' : (r.online ? 'Online' : 'Offline'),
                  r.bankName == null ? 'No bank account' : '${r.bankName} ••${r.accountLast4}${r.bankNameMatches == false ? ' (name differs)' : ''}',
                  if (r.lastSeenAt != null) 'seen ${ago(r.lastSeenAt!)}',
                ].join(' · '),
              ),
              trailing: Row(
                mainAxisSize: MainAxisSize.min,
                children: [
                  if (r.bankNameMatches == false)
                    OutlinedButton(
                      key: Key('accept-rider-name-${r.userId}'),
                      style: compactOutlined,
                      onPressed: () async {
                        if (!await confirm(
                          context,
                          title: 'Accept this account name?',
                          body:
                              'The bank holds it as "${r.accountName}", which does not look like ${r.name ?? r.phone}. Payouts to this rider will go to it.',
                          yes: 'Accept',
                        )) {
                          return;
                        }
                        if (!context.mounted) return;
                        await runAction(
                          context,
                          () => api.post<void>('/admin/riders/${r.userId}/bank/accept-name'),
                          'Account accepted',
                          after: refresh,
                        );
                      },
                      child: const Text('Accept account name'),
                    ),
                  if (r.bankNameMatches == false && r.status == 'active') const SizedBox(width: 8),
                  if (r.status == 'active')
                    OutlinedButton(
                      style: compactOutlined,
                      onPressed: () async {
                        if (!await confirm(
                          context,
                          title: 'Suspend ${r.name ?? r.phone}?',
                          body: 'They go offline and lose access to the rider app.',
                          yes: 'Suspend',
                        )) {
                          return;
                        }
                        if (!context.mounted) return;
                        await runAction(context, () => api.post<void>('/admin/riders/${r.userId}/suspend'), 'Suspended', after: refresh);
                      },
                      child: const Text('Suspend'),
                    ),
                ],
              ),
            );
          },
        ),
      ),
    );
  }
}

/// What operations can pick when registering a rider (the server accepts only these).
const _vehicles = ['Motorcycle', 'Bicycle', 'Tricycle', 'Car', 'Van'];

class _RegisterRider extends StatefulWidget {
  const _RegisterRider();

  @override
  State<_RegisterRider> createState() => _RegisterRiderState();
}

class _RegisterRiderState extends State<_RegisterRider> {
  final _phone = TextEditingController();
  String _vehicle = 'Motorcycle';
  final _plate = TextEditingController();
  bool _cold = false;

  @override
  void dispose() {
    for (final c in [_phone, _plate]) {
      c.dispose();
    }
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final phone = normaliseNigerianPhone(_phone.text);
    return AlertDialog(
      title: const Text('Register a rider'),
      content: SizedBox(
        width: 400,
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            TextField(
              controller: _phone,
              autofocus: true,
              keyboardType: TextInputType.phone,
              onChanged: (_) => setState(() {}),
              decoration: InputDecoration(
                labelText: 'Mobile number',
                hintText: '0803 123 4567',
                errorText: _phone.text.isNotEmpty && phone == null ? 'Enter a Nigerian mobile number' : null,
              ),
            ),
            const SizedBox(height: 10),
            DropdownButtonFormField<String>(
              key: const Key('register-vehicle'),
              initialValue: _vehicle,
              decoration: const InputDecoration(labelText: 'Vehicle'),
              items: [for (final v in _vehicles) DropdownMenuItem(value: v, child: Text(v))],
              onChanged: (v) => setState(() {
                _vehicle = v ?? _vehicle;
                if (_vehicle == 'Bicycle') _plate.clear(); // no plate on a bicycle
              }),
            ),
            if (_vehicle != 'Bicycle') ...[
              const SizedBox(height: 10),
              TextField(
                controller: _plate,
                textCapitalization: TextCapitalization.characters,
                decoration: const InputDecoration(labelText: 'Plate number (optional)'),
              ),
            ],
            CheckboxListTile(
              contentPadding: EdgeInsets.zero,
              controlAffinity: ListTileControlAffinity.leading,
              value: _cold,
              onChanged: (v) => setState(() => _cold = v ?? false),
              title: const Text('Carries a cold box (insulin, vaccines)'),
            ),
          ],
        ),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel')),
        FilledButton(
          style: compactButton,
          onPressed: phone == null
              ? null
              : () => Navigator.pop(context, {
                  'phone': phone,
                  'vehicle': _vehicle,
                  'plate': _plate.text.trim().isEmpty ? null : _plate.text.trim().toUpperCase(),
                  'coldChain': _cold,
                }),
          child: const Text('Register'),
        ),
      ],
    );
  }
}
