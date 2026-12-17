import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../core/auth/auth_controller.dart';
import '../core/config.dart';
import '../core/theme/tokens.dart';
import '../core/onboarding/onboarding_widgets.dart';
import '../core/payout/payout_models.dart';
import '../core/widgets/kora_icons.dart';
import '../core/session.dart';
import '../core/widgets/widgets.dart';
import '../core/widgets/workspace.dart';
import 'doctor_providers.dart';

class _Section {
  const _Section(this.path, this.label, this.icon);
  final String path, label;
  final String icon;
}

const _sections = [
  _Section('consults', 'Consults', KoraIcons.calendar),
  _Section('availability', 'Hours', KoraIcons.clock),
  _Section('earnings', 'Earnings', KoraIcons.wallet),
];

/// Frame around one doctor's workspace: side rail on tablets and desktops, bottom bar on phones.
class DoctorShell extends ConsumerWidget {
  const DoctorShell({super.key, required this.doctorId, required this.location, required this.child});
  final String doctorId, location;
  final Widget child;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    return ref
        .watch(doctorProvider(doctorId))
        .when(
          loading: () => const Scaffold(body: LoadingView()),
          error: (e, _) => Scaffold(
            body: MessageView(
              icon: Icons.wifi_off_rounded,
              title: 'Could not load your profile.',
              actionLabel: 'Try again',
              onAction: () => ref.invalidate(doctorProvider(doctorId)),
            ),
          ),
          data: (d) {
            if (d == null) {
              return Scaffold(
                body: MessageView(
                  icon: Icons.lock_outline_rounded,
                  title: 'No access',
                  body: 'This profile is not approved yet, or belongs to another account.',
                  actionLabel: 'Back',
                  onAction: () => context.go('/'),
                ),
              );
            }
            final current = _sections.indexWhere((s) => location.startsWith('/d/$doctorId/${s.path}'));
            final index = current < 0 ? 0 : current;
            void go(int i) => context.go('/d/$doctorId/${_sections[i].path}');
            final me = ref.watch(meProvider).value;
            Widget? banner;
            if (index == 0) {
              final hours = ref.watch(availabilityProvider(doctorId)).value;
              final payout = ref.watch(payoutAccountProvider(PayoutPaths.vendor('doctor', doctorId).account));
              if (hours != null && payout.hasValue) {
                banner = getStartedBanner(
                  title: 'Open your diary',
                  subtitle: 'Two steps and patients can book you.',
                  items: [
                    ChecklistItem(label: 'Set your hours', detail: 'Choose the days and times you take consults. Patients only see slots inside them.', done: hours.isNotEmpty, svg: KoraIcons.clock, onTap: () => context.go('/d/$doctorId/availability')),
                    ChecklistItem(label: 'Add your payout account', detail: 'Tell us where to send your payouts. Until then settlements wait for bank details.', done: payout.value != null, svg: KoraIcons.bank, onTap: () => context.go('/d/$doctorId/earnings')),
                  ],
                );
              }
            }
            return WorkspaceFrame(
              banner: banner,
              brandSvg: KoraIcons.steth,
              brandName: AppConfig.brandName,
              brandTone: c.primary,
              items: [for (final s in _sections) NavItem(s.label, s.icon)],
              index: index,
              onSelect: go,
              eyebrow: '${d.fullName} · ${d.specialty}',
              accountName: d.fullName,
              accountRole: me?.phone ?? d.specialty,
              menu: [MenuAction('Sign out of ${AppConfig.brandName}', KoraIcons.logout, () => ref.read(authProvider.notifier).signOut())],
              child: child,
            );
          },
        );
  }
}
