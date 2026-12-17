import 'package:flutter/material.dart';
import 'package:go_router/go_router.dart';

import '../core/config.dart';
import '../core/theme/tokens.dart';
import '../core/widgets/kora_icons.dart';
import '../core/widgets/shifa_mark.dart';

class _Dest {
  const _Dest(this.label, this.svg);
  final String label, svg;
}

const _destinations = [
  _Dest('Home', KoraIcons.home),
  _Dest('Orders', KoraIcons.orders),
  _Dest('AI Chat', KoraIcons.ai),
  _Dest('Profile', KoraIcons.user),
];

/// The desktop sidebar's seven items (prototype): tabs switch branches, the others open their page.
const _sidebarItems = [
  (label: 'Home', svg: KoraIcons.home, branch: 0, route: null),
  (label: 'Orders', svg: KoraIcons.orders, branch: 1, route: null),
  (label: 'See a doctor', svg: KoraIcons.steth, branch: null, route: '/doctors'),
  (label: 'Lab tests', svg: KoraIcons.flask, branch: null, route: '/labs'),
  (label: 'Refills', svg: KoraIcons.repeat, branch: null, route: '/refills'),
  (label: 'AI Chat', svg: KoraIcons.ai, branch: 2, route: null),
  (label: 'Profile', svg: KoraIcons.user, branch: 3, route: null),
];

/// Phone (< 600): floating bottom bar with the prototype's centre scan button.
/// Tablet (600–999): navigation rail. Desktop (≥ 1000): sidebar with the brand and a scan button.
class AppShell extends StatelessWidget {
  const AppShell({super.key, required this.shell});
  final StatefulNavigationShell shell;

  void _go(int i) => shell.goBranch(i, initialLocation: i == shell.currentIndex);

  @override
  Widget build(BuildContext context) {
    final width = MediaQuery.sizeOf(context).width;
    if (width < 600) {
      return Scaffold(
        body: shell,
        // Pages scroll under the floating bar; they pad by MediaQuery.paddingOf(context).bottom (or SafeArea).
        extendBody: true,
        bottomNavigationBar: _BottomBar(index: shell.currentIndex, onSelect: _go),
      );
    }
    final c = context.colors;
    final side = width >= 1000
        ? _Sidebar(index: shell.currentIndex, onSelect: _go)
        : NavigationRail(
            backgroundColor: c.canvas,
            selectedIndex: shell.currentIndex,
            onDestinationSelected: _go,
            labelType: NavigationRailLabelType.all,
            leading: Padding(
              padding: const EdgeInsets.only(bottom: 16),
              child: FloatingActionButton(
                heroTag: 'scan',
                tooltip: 'Upload prescription',
                backgroundColor: c.ink,
                foregroundColor: c.onInk,
                onPressed: () => context.push('/prescriptions'),
                child: KoraIcon(KoraIcons.scan, size: 24, color: c.onInk),
              ),
            ),
            destinations: [
              for (final d in _destinations)
                NavigationRailDestination(icon: KoraIcon(d.svg, color: c.muted), selectedIcon: KoraIcon(d.svg, color: c.ink, filled: true), label: Text(d.label)),
            ],
          );
    return Scaffold(
      body: Row(
        children: [
          side,
          VerticalDivider(width: 1, color: c.line),
          Expanded(child: shell),
        ],
      ),
    );
  }
}

class _BottomBar extends StatelessWidget {
  const _BottomBar({required this.index, required this.onSelect});
  final int index;
  final ValueChanged<int> onSelect;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    Widget tab(int i) {
      final d = _destinations[i];
      final on = i == index;
      return Expanded(
        child: InkWell(
          onTap: () => onSelect(i),
          child: Semantics(
            selected: on,
            button: true,
            label: d.label,
            child: Column(
              mainAxisAlignment: MainAxisAlignment.center,
              children: [
                KoraIcon(d.svg, size: 24, color: on ? c.ink : c.muted, filled: on),
                const SizedBox(height: 2),
                Text(
                  d.label,
                  style: TextStyle(fontSize: 12, color: on ? c.ink : c.muted, fontWeight: on ? FontWeight.w600 : FontWeight.w400),
                ),
              ],
            ),
          ),
        ),
      );
    }

    // The bar has a fixed height: labels follow the user's text size up to 1.3x, like platform tab bars.
    return MediaQuery.withClampedTextScaling(
      maxScaleFactor: 1.3,
      child: SafeArea(
        minimum: const EdgeInsets.fromLTRB(12, 0, 12, 10),
        child: SizedBox(
          height: 84,
          child: Stack(
            clipBehavior: Clip.none,
            alignment: Alignment.topCenter,
            children: [
              Container(
                decoration: BoxDecoration(
                  color: c.surface,
                  borderRadius: BorderRadius.circular(30),
                  boxShadow: [BoxShadow(color: Colors.black.withValues(alpha: 0.08), blurRadius: 24, offset: const Offset(0, -4))],
                ),
                child: Row(children: [tab(0), tab(1), const SizedBox(width: 76), tab(2), tab(3)]),
              ),
              Positioned(
                top: -26,
                child: Tooltip(
                  message: 'Upload prescription',
                  child: Material(
                    color: c.ink,
                    shape: const CircleBorder(),
                    elevation: 6,
                    child: InkWell(
                      customBorder: const CircleBorder(),
                      onTap: () => context.push('/prescriptions'),
                      child: SizedBox.square(dimension: 72, child: Center(child: KoraIcon(KoraIcons.scan, size: 30, color: c.onInk))),
                    ),
                  ),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _Sidebar extends StatelessWidget {
  const _Sidebar({required this.index, required this.onSelect});
  final int index;
  final ValueChanged<int> onSelect;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return SizedBox(
      width: 260,
      child: SafeArea(
        child: Padding(
          padding: const EdgeInsets.fromLTRB(20, 28, 20, 20),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Row(
                children: [
                  const ShifaMark(size: 36),
                  const SizedBox(width: 10),
                  Expanded(
                    child: Text(
                      AppConfig.brandName,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: context.text.titleLarge?.copyWith(fontWeight: FontWeight.w800),
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 28),
              for (final item in _sidebarItems)
                Builder(
                  builder: (_) {
                    final on = item.branch == index;
                    return Padding(
                      padding: const EdgeInsets.only(bottom: 4),
                      child: Material(
                        color: on ? c.surface : Colors.transparent,
                        shape: const StadiumBorder(),
                        child: ListTile(
                          shape: const StadiumBorder(),
                          leading: KoraIcon(item.svg, size: 22, color: on ? c.ink : c.muted, filled: on),
                          title: Text(
                            item.label,
                            style: TextStyle(fontWeight: on ? FontWeight.w600 : FontWeight.w400, color: on ? c.ink : c.muted),
                          ),
                          onTap: () => item.branch != null ? onSelect(item.branch!) : context.push(item.route!),
                        ),
                      ),
                    );
                  },
                ),
              const Spacer(),
              FilledButton.icon(
                onPressed: () => context.push('/prescriptions'),
                icon: KoraIcon(KoraIcons.scan, size: 20, color: c.onInk),
                label: const Text('Upload prescription'),
              ),
            ],
          ),
        ),
      ),
    );
  }
}
