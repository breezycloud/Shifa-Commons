import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/auth/auth_controller.dart';
import '../../core/public_config.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/actions.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/widgets.dart';
import '../checkout/address_sheet.dart';

class ProfileScreen extends ConsumerWidget {
  const ProfileScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final me = ref.watch(meProvider);
    final addresses = ref.watch(addressesProvider);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Profile', showBack: false),
      body: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 640),
          child: ListView(
            padding: EdgeInsets.fromLTRB(16, 8, 16, 120 + MediaQuery.paddingOf(context).bottom),
            children: [
              me.when(
                loading: () => const LoadingView(),
                error: (e, _) => Text(ApiException.from(e).message),
                data: (m) => SurfaceCard(
                  onTap: () => context.push('/profile/edit'),
                  child: Row(
                    children: [
                      Container(
                        width: 56,
                        height: 56,
                        alignment: Alignment.center,
                        decoration: BoxDecoration(color: c.accentSoft, shape: BoxShape.circle),
                        child: Text(_initials(m.fullName ?? m.phone ?? '?'), style: TextStyle(color: c.ink, fontWeight: FontWeight.w700, fontSize: 17)),
                      ),
                      const SizedBox(width: 14),
                      Expanded(
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Text(m.fullName ?? 'Add your name', style: const TextStyle(fontSize: 19, fontWeight: FontWeight.w600)),
                            Text(m.phone ?? m.email ?? '', style: TextStyle(color: c.muted)),
                          ],
                        ),
                      ),
                      Icon(Icons.chevron_right, color: c.muted),
                    ],
                  ),
                ),
              ),
              const SizedBox(height: 16),
              SectionHeader('Addresses', action: 'Add', onAction: () => showAddAddressSheet(context)),
              addresses.when(
                loading: () => const LoadingView(),
                error: (e, _) => Text(ApiException.from(e).message),
                data: (list) => list.isEmpty
                    ? Text('No saved address. We use ${ref.watch(placeProvider).label} to find pharmacies.', style: TextStyle(color: c.muted))
                    : Column(
                        children: [
                          for (final a in list)
                            ListTile(
                              contentPadding: EdgeInsets.zero,
                              leading: Icon(a.isDefault ? Icons.home_rounded : Icons.place_outlined),
                              title: Text(a.label),
                              subtitle: Text([a.line1, if (a.landmark != null) a.landmark].join(' · ')),
                              trailing: IconButton(
                                tooltip: 'Remove ${a.label}',
                                icon: const Icon(Icons.delete_outline_rounded),
                                onPressed: () async {
                                  if (!await confirm(context, title: 'Remove this address?', body: '${a.label}: ${a.line1}', yes: 'Remove')) return;
                                  if (!context.mounted) return;
                                  await runAction(
                                    context,
                                    () => ref.read(apiClientProvider).delete<void>('/me/addresses/${a.id}'),
                                    'Address removed',
                                    after: () => ref.invalidate(addressesProvider),
                                  );
                                },
                              ),
                            ),
                        ],
                      ),
              ),
              const SizedBox(height: 16),
              SurfaceCard(
                padding: const EdgeInsets.symmetric(vertical: 6),
                child: Column(
                  children: [
                    _NavRow(svg: KoraIcons.doc, label: 'Prescriptions', onTap: () => context.push('/prescriptions')),
                    _NavRow(svg: KoraIcons.steth, label: 'Consultations', onTap: () => context.push('/consults')),
                    _NavRow(svg: KoraIcons.flask, label: 'Lab tests', onTap: () => context.push('/lab-bookings')),
                    _NavRow(svg: KoraIcons.repeat, label: 'Refills', onTap: () => context.push('/refills')),
                    _NavRow(svg: KoraIcons.orders, label: 'Orders', onTap: () => context.go('/orders')),
                  ],
                ),
              ),
              const SizedBox(height: 16),
              SurfaceCard(
                padding: const EdgeInsets.symmetric(vertical: 6),
                child: Column(
                  children: [
                    _NavRow(svg: KoraIcons.user, label: 'Your details', onTap: () => context.push('/profile/edit')),
                    _NavRow(svg: KoraIcons.heart, label: 'Health profile', onTap: () => context.push('/profile/health')),
                    _NavRow(svg: KoraIcons.family, label: 'People you care for', onTap: () => context.push('/profile/people')),
                    _NavRow(svg: KoraIcons.bell, label: 'Notifications', onTap: () => context.push('/profile/notifications')),
                    _NavRow(svg: KoraIcons.shield, label: 'Privacy and data', onTap: () => context.push('/profile/privacy')),
                  ],
                ),
              ),
              const SizedBox(height: 16),
              SurfaceCard(
                padding: const EdgeInsets.symmetric(vertical: 4),
                child: SwitchListTile(
                  key: const Key('low-data-switch'),
                  title: const Text('Low-data mode'),
                  subtitle: const Text('Compress uploaded prescriptions and cap video consult bitrate on slow mobile networks.'),
                  value: ref.watch(lowDataModeProvider),
                  onChanged: (v) => ref.read(lowDataModeProvider.notifier).setEnabled(v),
                ),
              ),
              const SizedBox(height: 24),
              OutlinedButton.icon(
                icon: const Icon(Icons.logout_rounded),
                label: const Text('Sign out'),
                onPressed: () => ref.read(authProvider.notifier).signOut(),
              ),
            ],
          ),
        ),
      ),
    );
  }

  static String _initials(String name) {
    final parts = name.trim().split(RegExp(r'\s+')).where((p) => p.isNotEmpty && !p.startsWith('+')).toList();
    if (parts.isEmpty) return '•';
    return parts.take(2).map((p) => p[0].toUpperCase()).join();
  }
}

/// One row of the prototype's profile lists: a 40 px icon tile, the label and a chevron.
class _NavRow extends StatelessWidget {
  const _NavRow({required this.svg, required this.label, required this.onTap});

  final String svg, label;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return InkWell(
      onTap: onTap,
      child: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 18, vertical: 10),
        child: Row(
          children: [
            Container(
              width: 40,
              height: 40,
              decoration: BoxDecoration(color: c.canvas, borderRadius: BorderRadius.circular(14)),
              child: Center(child: KoraIcon(svg, size: 20, color: c.ink)),
            ),
            const SizedBox(width: 14),
            Expanded(child: Text(label, style: const TextStyle(fontSize: 15.5, fontWeight: FontWeight.w500))),
            KoraIcon('<path d="M9 5l7 7-7 7"/>', size: 18, color: c.muted),
          ],
        ),
      ),
    );
  }
}
