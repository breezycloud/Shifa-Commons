import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../core/api/api_error.dart';
import '../core/auth/auth_controller.dart';
import '../core/config.dart';
import '../core/theme/tokens.dart';
import '../core/session.dart';
import '../core/onboarding/onboarding_widgets.dart';
import '../core/payout/payout_models.dart';
import '../core/widgets/kora_icons.dart';
import '../core/widgets/widgets.dart';
import '../core/widgets/workspace.dart';
import 'partner_models.dart';
import 'partner_providers.dart';

class _Section {
  const _Section(this.path, this.label, this.icon, {this.ownerOnly = false, String? shortLabel}) : shortLabel = shortLabel ?? label;
  final String path, label;

  /// Label in the phone bottom bar, where five destinations leave room for about nine characters.
  final String shortLabel;
  final String icon;
  final bool ownerOnly;
}

const _sections = [
  _Section('orders', 'Orders', KoraIcons.orders),
  _Section('prescriptions', 'Prescriptions', KoraIcons.doc, shortLabel: 'Rx'),
  _Section('stock', 'Stock', KoraIcons.box),
  _Section('earnings', 'Earnings', KoraIcons.wallet, ownerOnly: true),
  _Section('staff', 'Team', KoraIcons.users, ownerOnly: true),
];

/// Frame around one pharmacy's workspace: side rail on tablets and desktops (the counter
/// usually runs on a laptop or tablet), bottom bar on phones. Owner-only sections are hidden for staff.
class WorkspaceShell extends ConsumerWidget {
  const WorkspaceShell({super.key, required this.pharmacyId, required this.location, required this.child});
  final String pharmacyId, location;
  final Widget child;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    return ref
        .watch(pharmacyProvider(pharmacyId))
        .when(
          loading: () => const Scaffold(body: LoadingView()),
          error: (e, _) => Scaffold(
            body: MessageView(
              icon: Icons.wifi_off_rounded,
              title: ApiException.from(e).message,
              actionLabel: 'Try again',
              onAction: () => ref.invalidate(myPharmaciesProvider),
            ),
          ),
          data: (p) {
            if (p == null) {
              return Scaffold(
                body: MessageView(
                  icon: Icons.lock_outline_rounded,
                  title: 'You do not have access to this pharmacy',
                  body: 'Ask the owner to add you, or choose another pharmacy.',
                  actionLabel: 'Your pharmacies',
                  onAction: () => context.go('/'),
                ),
              );
            }
            final sections = _sections.where((s) => !s.ownerOnly || p.isOwner).toList();
            final current = sections.indexWhere((s) => location.startsWith('/p/$pharmacyId/${s.path}'));
            final index = current < 0 ? 0 : current;
            void go(int i) => context.go('/p/$pharmacyId/${sections[i].path}');

            final me = ref.watch(meProvider).value;
            final several = (ref.watch(myPharmaciesProvider).value ?? const []).length > 1;
            Widget? banner;
            if (index == 0 && p.isOwner) {
              final stock = ref.watch(listingsProvider((p.id, ''))).value;
              final team = ref.watch(staffProvider(p.id)).value;
              final payout = ref.watch(payoutAccountProvider(PayoutPaths.vendor('pharmacy', p.id).account));
              if (stock != null && team != null && payout.hasValue) {
                banner = getStartedBanner(
                  title: 'Get your pharmacy ready',
                  subtitle: 'Three things and patients can order from you.',
                  items: [
                    ChecklistItem(label: 'Add your stock', detail: 'Patients only see medicines you list with a price and a quantity.', done: stock.isNotEmpty, svg: KoraIcons.box, onTap: () => context.go('/p/${p.id}/stock')),
                    ChecklistItem(label: 'Add your team', detail: 'Give pharmacists and counter staff their own sign-in.', done: team.map((m) => m.userId).toSet().length > 1, svg: KoraIcons.users, onTap: () => context.go('/p/${p.id}/staff')),
                    ChecklistItem(label: 'Add your payout account', detail: 'Tell us where to send your payouts. Until then settlements wait for bank details.', done: payout.value != null, svg: KoraIcons.bank, onTap: () => context.go('/p/${p.id}/earnings')),
                  ],
                );
              }
            }
            return WorkspaceFrame(
              banner: banner,
              brandSvg: KoraIcons.store,
              brandName: p.name,
              brandTone: c.primary,
              items: [for (final s in sections) NavItem(s.label, s.icon, short: s.shortLabel)],
              index: index,
              onSelect: go,
              eyebrow: [p.name, p.area].whereType<String>().join(' · '),
              accountName: me?.fullName ?? me?.phone ?? p.name,
              accountRole: p.roles.map(PharmacyRoles.label).join(', '),
              menu: [
                if (several) MenuAction('Switch pharmacy', KoraIcons.store, () => context.go('/')),
                MenuAction('List another pharmacy', KoraIcons.plus, () => context.push('/apply')),
                MenuAction('Sign out of ${AppConfig.brandName}', KoraIcons.logout, () => ref.read(authProvider.notifier).signOut()),
              ],
              child: child,
            );
          },
        );
  }
}
