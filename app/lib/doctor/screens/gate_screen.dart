import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/auth/auth_controller.dart';
import '../../core/config.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/onboarding/application_screen.dart';
import '../../core/onboarding/onboarding_widgets.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/widgets.dart';
import 'apply_screen.dart';
import '../doctor_models.dart';
import '../doctor_providers.dart';

/// Landing page after sign-in: open your doctor profile, follow an application under review,
/// or apply to consult on the platform.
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
      ref.invalidate(myDoctorsProvider);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _checking = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final mine = ref.watch(myDoctorsProvider);

    ref.listen(myDoctorsProvider, (_, next) {
      final list = next.value;
      if (list == null) return;
      if (!_refreshedOnce && list.any((d) => d.status == 'active' && d.roles.isEmpty)) {
        _refreshedOnce = true;
        _checkAgain();
        return;
      }
      if (list.length == 1 && list.single.canWork) context.go('/d/${list.single.id}/consults');
    });

    return Scaffold(
      appBar: AppBar(
        title: const Text('${AppConfig.brandName} for doctors'),
        actions: [TextButton(onPressed: () => ref.read(authProvider.notifier).signOut(), child: const Text('Sign out'))],
      ),
      body: mine.when(
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(myDoctorsProvider),
        ),
        data: (list) {
          if (list.isEmpty) {
            return ApplyIntro(
              svg: KoraIcons.steth,
              tone: c.primarySoft,
              title: 'Consult with patients across Abuja',
              lead: 'Set your hours, take chat and video consults, and prescribe electronically. Patients book and pay in the app.',
              needs: const ['Your MDCN folio number and full registration', 'A photo of your MDCN licence', 'A photo ID (national ID, passport or voter\'s card)', 'Your consult fee. You can change it later'],
              cta: 'Apply as a doctor',
              onApply: () => context.push('/apply'),
            );
          }
          openJustApplied(context, ref, ApplicantKind.doctor, [for (final d in list) (id: d.id, name: d.fullName, status: d.status)], editBuilder: (id) => ApplyScreen(editId: id), onChanged: () => ref.invalidate(myDoctorsProvider));
          return Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 560),
              child: ListView(
                padding: const EdgeInsets.all(16),
                children: [
                  Text('Your profile', style: context.text.titleLarge),
                  const SizedBox(height: 12),
                  for (final d in list)
                    Padding(
                      padding: const EdgeInsets.only(bottom: 10),
                      child: SurfaceCard(
                        onTap: d.canWork ? () => context.go('/d/${d.id}/consults') : () => openApplication(context, kind: ApplicantKind.doctor, id: d.id, name: d.fullName, status: d.status, editBuilder: (id) => ApplyScreen(editId: id), onChanged: () => ref.invalidate(myDoctorsProvider)),
                        child: Row(
                          children: [
                            Container(
                              width: 44,
                              height: 44,
                              alignment: Alignment.center,
                              decoration: BoxDecoration(color: c.primarySoft, borderRadius: BorderRadius.circular(14)),
                              child: const Icon(Icons.medical_services_outlined),
                            ),
                            const SizedBox(width: 12),
                            Expanded(
                              child: Column(
                                crossAxisAlignment: CrossAxisAlignment.start,
                                children: [
                                  Text(d.fullName, style: context.text.titleMedium),
                                  Text('${d.specialty} · ${naira(d.feeKobo)} per consult', style: TextStyle(color: c.muted, fontSize: 13)),
                                  if (!d.canWork) Padding(padding: const EdgeInsets.only(top: 6), child: DocumentsProgress(basePath: documentsBasePath(ApplicantKind.doctor, d.id))),
                                ],
                              ),
                            ),
                            if (d.canWork) const Icon(Icons.chevron_right) else StatusPill(_label(d), tone: _tone(d)),
                          ],
                        ),
                      ),
                    ),
                  if (list.any((d) => !d.canWork))
                    OutlinedButton.icon(
                      onPressed: _checking ? null : _checkAgain,
                      icon: const Icon(Icons.refresh_rounded),
                      label: Text(_checking ? 'Checking…' : 'Check my application again'),
                    ),
                ],
              ),
            ),
          );
        },
      ),
    );
  }

  static String _label(MyDoctor d) => switch (d.status) {
    'pending' => 'Under review',
    'needs_changes' => 'Needs changes',
    'rejected' => 'Not approved',
    'suspended' => 'Suspended',
    _ => 'Approved',
  };

  static Tone _tone(MyDoctor d) => switch (d.status) {
    'pending' => Tone.warn,
    'needs_changes' => Tone.warn,
    'rejected' => Tone.bad,
    'suspended' => Tone.bad,
    _ => Tone.good,
  };
}
