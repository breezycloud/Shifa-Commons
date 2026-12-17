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
import 'lab_providers.dart';

class _Section {
  const _Section(this.path, this.label, this.icon, {this.ownerOnly = false});
  final String path, label;
  final String icon;
  final bool ownerOnly;
}

const _sections = [
  _Section('bookings', 'Bookings', KoraIcons.calendar),
  _Section('tests', 'Tests', KoraIcons.flask),
  _Section('earnings', 'Earnings', KoraIcons.wallet, ownerOnly: true),
  _Section('team', 'Team', KoraIcons.users, ownerOnly: true),
];

/// Frame around one lab's workspace: side rail on tablets and desktops, bottom bar on phones. The team is the owner's.
class LabShell extends ConsumerWidget {
  const LabShell({super.key, required this.labId, required this.location, required this.child});
  final String labId, location;
  final Widget child;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    return ref
        .watch(labProvider(labId))
        .when(
          loading: () => const Scaffold(body: LoadingView()),
          error: (e, _) => Scaffold(
            body: MessageView(
              icon: Icons.wifi_off_rounded,
              title: 'Could not load your lab.',
              actionLabel: 'Try again',
              onAction: () => ref.invalidate(labProvider(labId)),
            ),
          ),
          data: (lab) {
            if (lab == null) {
              return Scaffold(
                body: MessageView(
                  icon: Icons.lock_outline_rounded,
                  title: 'No access',
                  body: 'This lab is not approved yet, or you do not work there.',
                  actionLabel: 'Back',
                  onAction: () => context.go('/'),
                ),
              );
            }
            final sections = _sections.where((s) => !s.ownerOnly || lab.isOwner).toList();
            final current = sections.indexWhere((s) => location.startsWith('/l/$labId/${s.path}'));
            final index = current < 0 ? 0 : current;
            void go(int i) => context.go('/l/$labId/${sections[i].path}');
            final me = ref.watch(meProvider).value;
            Widget? banner;
            if (index == 0 && lab.isOwner) {
              final tests = ref.watch(labTestsProvider(labId)).value;
              final team = ref.watch(labStaffProvider(labId)).value;
              final payout = ref.watch(payoutAccountProvider(PayoutPaths.vendor('lab', labId).account));
              if (tests != null && team != null && payout.hasValue) {
                banner = getStartedBanner(
                  title: 'Get your lab ready',
                  subtitle: 'Three things and patients can book you.',
                  items: [
                    ChecklistItem(label: 'Add your tests', detail: 'List each test with its price, sample type and turnaround.', done: tests.isNotEmpty, svg: KoraIcons.flask, onTap: () => context.go('/l/$labId/tests')),
                    ChecklistItem(label: 'Add your team', detail: 'Give your scientists and phlebotomists their own sign-in.', done: team.map((m) => m.userId).toSet().length > 1, svg: KoraIcons.users, onTap: () => context.go('/l/$labId/team')),
                    ChecklistItem(label: 'Add your payout account', detail: 'Tell us where to send your payouts. Until then settlements wait for bank details.', done: payout.value != null, svg: KoraIcons.bank, onTap: () => context.go('/l/$labId/earnings')),
                  ],
                );
              }
            }
            return WorkspaceFrame(
              banner: banner,
              brandSvg: KoraIcons.flask,
              brandName: lab.name,
              brandTone: c.accentSoft,
              items: [for (final s in sections) NavItem(s.label, s.icon)],
              index: index,
              onSelect: go,
              eyebrow: lab.name,
              accountName: me?.fullName ?? me?.phone ?? lab.name,
              accountRole: lab.isOwner ? 'Owner' : 'Staff',
              menu: [MenuAction('Sign out of ${AppConfig.brandName}', KoraIcons.logout, () => ref.read(authProvider.notifier).signOut())],
              child: child,
            );
          },
        );
  }
}
