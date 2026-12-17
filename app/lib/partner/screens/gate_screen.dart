import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/auth/auth_controller.dart';
import '../../core/config.dart';
import '../../core/theme/tokens.dart';
import '../../core/onboarding/application_screen.dart';
import '../../core/onboarding/onboarding_widgets.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/widgets.dart';
import 'apply_screen.dart';
import '../partner_models.dart';
import '../partner_providers.dart';

/// Landing page after sign-in: open the one pharmacy you work at, choose between several,
/// follow an application under review, or apply to list a pharmacy.
class GateScreen extends ConsumerStatefulWidget {
  const GateScreen({super.key});

  @override
  ConsumerState<GateScreen> createState() => _GateScreenState();
}

class _GateScreenState extends ConsumerState<GateScreen> {
  bool _refreshedOnce = false;
  bool _checking = false;

  /// Roles live in the access token. After an approval the token is stale, so swap it once.
  Future<void> _checkAgain() async {
    setState(() => _checking = true);
    try {
      await ref.read(apiClientProvider).refreshSession();
      ref.invalidate(myPharmaciesProvider);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _checking = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final mine = ref.watch(myPharmaciesProvider);

    ref.listen(myPharmaciesProvider, (_, next) {
      final list = next.value;
      if (list == null) return;
      final workable = list.where((p) => p.canWork).toList();
      // Approved since this token was issued: refresh once, quietly.
      if (!_refreshedOnce && list.any((p) => p.status == 'active' && p.roles.isEmpty)) {
        _refreshedOnce = true;
        _checkAgain();
        return;
      }
      if (workable.length == 1 && list.every((p) => p.canWork)) context.go('/p/${workable.single.id}/orders');
    });

    return Scaffold(
      appBar: AppBar(
        title: const Text('${AppConfig.brandName} for pharmacies'),
        actions: [TextButton(onPressed: () => ref.read(authProvider.notifier).signOut(), child: const Text('Sign out'))],
      ),
      body: mine.when(
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(myPharmaciesProvider),
        ),
        data: (list) {
          if (list.isEmpty) {
            return ApplyIntro(
              svg: KoraIcons.store,
              tone: c.primarySoft,
              title: 'Put your pharmacy in front of Abuja',
              lead: 'Patients order medicines and send prescriptions online. You review, prepare and hand over, and riders do the delivery.',
              needs: const ['Your CAC registration certificate', 'The PCN premises licence', 'The superintendent pharmacist\'s name, PCN number and licence', 'The pharmacy\'s address. You will pin it on a map from inside the shop'],
              cta: 'Apply to list a pharmacy',
              onApply: () => context.push('/apply'),
              note: 'Work at a pharmacy that is already listed? Ask the owner to add your phone number under Team.',
            );
          }
          openJustApplied(context, ref, ApplicantKind.pharmacy, [for (final p in list) (id: p.id, name: p.name, status: p.status)], editBuilder: (id) => ApplyScreen(editId: id), onChanged: () => ref.invalidate(myPharmaciesProvider));
          return Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 560),
              child: ListView(
                padding: const EdgeInsets.all(16),
                children: [
                  Text('Your pharmacies', style: context.text.titleLarge),
                  const SizedBox(height: 12),
                  for (final p in list)
                    Padding(
                      padding: const EdgeInsets.only(bottom: 10),
                      child: SurfaceCard(
                        onTap: p.canWork ? () => context.go('/p/${p.id}/orders') : () => openApplication(context, kind: ApplicantKind.pharmacy, id: p.id, name: p.name, status: p.status, editBuilder: (id) => ApplyScreen(editId: id), onChanged: () => ref.invalidate(myPharmaciesProvider)),
                        child: Row(
                          children: [
                            Container(
                              width: 44,
                              height: 44,
                              alignment: Alignment.center,
                              decoration: BoxDecoration(color: c.primarySoft, borderRadius: BorderRadius.circular(14)),
                              child: Text(p.name[0], style: const TextStyle(fontWeight: FontWeight.w700)),
                            ),
                            const SizedBox(width: 12),
                            Expanded(
                              child: Column(
                                crossAxisAlignment: CrossAxisAlignment.start,
                                children: [
                                  Text(p.name, style: context.text.titleMedium),
                                  Text(_subtitle(p), style: TextStyle(color: c.muted, fontSize: 13)),
                                  if (!p.canWork) Padding(padding: const EdgeInsets.only(top: 6), child: DocumentsProgress(basePath: documentsBasePath(ApplicantKind.pharmacy, p.id))),
                                ],
                              ),
                            ),
                            if (p.canWork) const Icon(Icons.chevron_right) else StatusPill(_statusLabel(p), tone: _tone(p)),
                          ],
                        ),
                      ),
                    ),
                  if (list.any((p) => !p.canWork)) ...[
                    const SizedBox(height: 8),
                    OutlinedButton.icon(
                      onPressed: _checking ? null : _checkAgain,
                      icon: const Icon(Icons.refresh_rounded),
                      label: Text(_checking ? 'Checking…' : 'Check my application again'),
                    ),
                  ],
                  const SizedBox(height: 8),
                  TextButton.icon(
                    onPressed: () => context.push('/apply'),
                    icon: const Icon(Icons.add_business_outlined),
                    label: const Text('List another pharmacy'),
                  ),
                ],
              ),
            ),
          );
        },
      ),
    );
  }

  static String _subtitle(MyPharmacy p) =>
      [if (p.area != null) p.area!, if (p.roles.isNotEmpty) p.roles.map(PharmacyRoles.label).join(', '), if (p.isOpen24h) 'Open 24h'].join(' · ');

  static String _statusLabel(MyPharmacy p) => switch (p.status) {
    'pending' => 'Under review',
    'needs_changes' => 'Needs changes',
    'rejected' => 'Not approved',
    'suspended' => 'Suspended',
    'active' => 'Approved',
    _ => p.status,
  };

  static Tone _tone(MyPharmacy p) => switch (p.status) {
    'pending' => Tone.warn,
    'needs_changes' => Tone.warn,
    'rejected' => Tone.bad,
    'suspended' => Tone.bad,
    _ => Tone.good,
  };
}
