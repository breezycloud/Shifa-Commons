import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../core/api/api_error.dart';
import '../core/auth/auth_controller.dart';
import '../core/config.dart';
import '../core/session.dart';
import '../core/theme/tokens.dart';
import '../core/widgets/kora_icons.dart';
import '../core/widgets/widgets.dart';
import '../core/widgets/workspace.dart';
import 'admin_models.dart';

class AdminSection {
  const AdminSection(this.path, this.label, this.icon, {this.finance = false, this.clinical = false});
  final String path, label;
  final String icon;

  /// Open to finance staff as well as admins.
  final bool finance;

  /// Open to clinical reviewers as well as admins.
  final bool clinical;
}

const adminSections = [
  AdminSection('/', 'Overview', KoraIcons.grid),
  AdminSection('/support', 'Support', KoraIcons.headset),
  AdminSection('/approvals', 'Approvals', KoraIcons.shield),
  AdminSection('/riders', 'Riders', KoraIcons.bike),
  AdminSection('/disputes', 'Disputes', KoraIcons.gavel),
  AdminSection('/knowledge-base', 'Knowledge & Safety', KoraIcons.ai, clinical: true),
  AdminSection('/payments', 'Payments', KoraIcons.bank, finance: true),
  AdminSection('/statements', 'Statements', KoraIcons.doc, finance: true),
  AdminSection('/rider-pay', 'Rider pay', KoraIcons.wallet, finance: true),
  AdminSection('/people', 'People', KoraIcons.users),
  AdminSection('/integrations', 'Integrations', KoraIcons.lock),
  AdminSection('/system', 'System', KoraIcons.gear),
];

/// Sections this account may open; empty = no console access.
List<AdminSection> sectionsFor(List<String> roles) {
  if (roles.contains(StaffRoles.admin)) return adminSections;
  final isFinance = roles.contains(StaffRoles.finance);
  final isClinical = roles.contains(StaffRoles.clinicalReviewer);
  if (!isFinance && !isClinical) return const [];
  return adminSections.where((s) => (isFinance && s.finance) || (isClinical && s.clinical)).toList();
}

/// Sidebar on desktop (where operations work), drawer on small screens.
class AdminShell extends ConsumerWidget {
  const AdminShell({super.key, required this.location, required this.child});
  final String location;
  final Widget child;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    return ref
        .watch(meProvider)
        .when(
          loading: () => const Scaffold(body: LoadingView()),
          error: (e, _) => Scaffold(
            body: MessageView(
              icon: Icons.wifi_off_rounded,
              title: ApiException.from(e).message,
              actionLabel: 'Try again',
              onAction: () => ref.invalidate(meProvider),
            ),
          ),
          data: (me) {
            final sections = sectionsFor(me.roles);
            if (sections.isEmpty) {
              return Scaffold(
                body: MessageView(
                  icon: Icons.lock_outline_rounded,
                  title: 'This console is for the operations team',
                  body: 'Ask an admin to give your account the admin, finance or clinical_reviewer role.',
                  actionLabel: 'Sign out',
                  onAction: () => ref.read(authProvider.notifier).signOut(),
                ),
              );
            }
            final current = sections.lastIndexWhere((s) => s.path == '/' ? location == '/' : location.startsWith(s.path));
            if (current < 0) {
              // e.g. finance staff landing on "/": send them to their first section.
              WidgetsBinding.instance.addPostFrameCallback((_) {
                if (context.mounted) context.go(sections.first.path);
              });
              return const Scaffold(body: LoadingView());
            }
            return WorkspaceFrame(
              brandSvg: KoraIcons.shield,
              brandName: 'Operations',
              brandTone: c.primary,
              items: [for (final s in sections) NavItem(s.label, s.icon)],
              index: current,
              onSelect: (i) => context.go(sections[i].path),
              wideAt: 900,
              eyebrow: '${AppConfig.brandName} operations',
              accountName: me.fullName ?? me.phone ?? 'Operations',
              accountRole: me.roles.where(StaffRoles.grantable.contains).map(StaffRoles.label).join(', '),
              menu: [MenuAction('Sign out', KoraIcons.logout, () => ref.read(authProvider.notifier).signOut())],
              child: child,
            );
          },
        );
  }
}

/// Page frame inside the console: a title row with optional actions, then content.
class AdminPage extends StatelessWidget {
  const AdminPage({super.key, required this.title, this.actions = const [], required this.child, this.subtitle, this.showTitle = false});
  final String title;

  /// Detail pages (an order, say) name themselves; a section's own page is named by the frame above it.
  final bool showTitle;
  final String? subtitle;
  final List<Widget> actions;
  final Widget child;

  @override
  Widget build(BuildContext context) {
    final wide = MediaQuery.sizeOf(context).width >= 900;
    final hasHeader = showTitle || subtitle != null || actions.isNotEmpty;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        if (hasHeader)
          Padding(
            padding: EdgeInsets.fromLTRB(24, 0, wide ? 28 : 24, 8),
            child: LayoutBuilder(
              builder: (context, box) {
                final text = Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    if (showTitle) Text(title, style: const TextStyle(fontSize: 22, fontWeight: FontWeight.w600, letterSpacing: -0.4)),
                    if (subtitle != null) Text(subtitle!, style: TextStyle(color: context.colors.muted, height: 1.35)),
                  ],
                );
                if (actions.isEmpty) return text;
                // A button beside the text must never squeeze it: on a narrow page it goes underneath.
                return box.maxWidth < 760
                    ? Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          text,
                          const SizedBox(height: 10),
                          Wrap(spacing: 8, runSpacing: 8, children: actions),
                        ],
                      )
                    : Row(
                        crossAxisAlignment: CrossAxisAlignment.center,
                        children: [
                          Expanded(child: text),
                          const SizedBox(width: 24),
                          ...actions,
                        ],
                      );
              },
            ),
          ),
        Expanded(
          // Rows in the console's lists are rounded white tiles on the canvas, like the cards around them.
          child: ListTileTheme(
            data: ListTileThemeData(
              tileColor: context.colors.surface,
              shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(22)),
              contentPadding: const EdgeInsets.symmetric(horizontal: 18, vertical: 2),
            ),
            child: child,
          ),
        ),
      ],
    );
  }
}
