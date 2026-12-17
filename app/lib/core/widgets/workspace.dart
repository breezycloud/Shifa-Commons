import 'package:flutter/material.dart';

import '../theme/tokens.dart';
import 'kora_icons.dart';

/// One destination in a workspace (operations console, pharmacy, doctor and lab apps).
class NavItem {
  const NavItem(this.label, this.svg, {String? short, this.badge = 0}) : short = short ?? label;
  final String label, svg;

  /// Label in the phone bottom bar, where five destinations leave room for about nine characters.
  final String short;

  /// A count to show on the item (e.g. orders waiting); 0 shows nothing.
  final int badge;
}

class MenuAction {
  const MenuAction(this.label, this.svg, this.onTap);
  final String label, svg;
  final VoidCallback onTap;
}

/// The frame every workspace app shares: a floating sidebar on tablets and desktops (brand, pill navigation, account card),
/// and on phones a header with the account button plus a floating bottom bar, or a menu sheet when there are more than five sections.
class WorkspaceFrame extends StatelessWidget {
  const WorkspaceFrame({
    super.key,
    required this.brandSvg,
    required this.brandName,
    required this.brandTone,
    required this.items,
    required this.index,
    required this.onSelect,
    required this.eyebrow,
    required this.accountName,
    required this.accountRole,
    required this.menu,
    required this.child,
    this.wideAt = 760,
    this.headerActions = const [],
    this.banner,
  });

  final String brandSvg, brandName;
  final Color brandTone;
  final List<NavItem> items;
  final int index;
  final ValueChanged<int> onSelect;

  /// Small line above the section title, e.g. the pharmacy's name.
  final String eyebrow;
  final String accountName, accountRole;
  final List<MenuAction> menu;
  final List<Widget> headerActions;
  final Widget child;

  /// Optional card above the page content (e.g. the "Get started" checklist on a new workspace's first section).
  final Widget? banner;
  final double wideAt;

  @override
  Widget build(BuildContext context) {
    final wide = MediaQuery.sizeOf(context).width >= wideAt;
    final c = context.colors;
    final title = items[index].label;
    if (wide) {
      return Scaffold(
        body: SafeArea(
          child: Row(
            children: [
              _Sidebar(frame: this),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    Padding(
                      padding: const EdgeInsets.fromLTRB(16, 24, 28, 8),
                      child: Row(
                        crossAxisAlignment: CrossAxisAlignment.end,
                        children: [
                          Expanded(
                            child: Column(
                              crossAxisAlignment: CrossAxisAlignment.start,
                              children: [
                                Text(eyebrow.toUpperCase(), maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600, letterSpacing: 0.9, color: c.muted)),
                                const SizedBox(height: 2),
                                Text(title, style: TextStyle(fontSize: 30, fontWeight: FontWeight.w600, letterSpacing: -0.8, color: c.ink)),
                              ],
                            ),
                          ),
                          ...headerActions,
                        ],
                      ),
                    ),
                    if (banner != null) Padding(padding: const EdgeInsets.fromLTRB(16, 4, 28, 12), child: banner),
                    Expanded(child: child),
                  ],
                ),
              ),
            ],
          ),
        ),
      );
    }

    final bottomBar = items.length <= 5;
    return Scaffold(
      drawer: bottomBar ? null : Drawer(backgroundColor: c.canvas, child: SafeArea(child: _SidebarBody(frame: this, closeOnSelect: true))),
      body: SafeArea(
        bottom: false,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 12, 16, 8),
              child: Row(
                children: [
                  if (!bottomBar)
                    Builder(
                      builder: (ctx) => Padding(
                        padding: const EdgeInsets.only(right: 12),
                        child: _RoundButton(svg: KoraIcons.grid, tooltip: 'Menu', onTap: () => Scaffold.of(ctx).openDrawer()),
                      ),
                    )
                  else
                    Padding(padding: const EdgeInsets.only(right: 12), child: BrandTile(svg: brandSvg, tone: brandTone, size: 48)),
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(eyebrow.toUpperCase(), maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 11, fontWeight: FontWeight.w600, letterSpacing: 0.9, color: c.muted)),
                        Text(title, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 22, fontWeight: FontWeight.w600, letterSpacing: -0.4, color: c.ink)),
                      ],
                    ),
                  ),
                  ...headerActions,
                  const SizedBox(width: 8),
                  _AccountMenu(frame: this, compact: true),
                ],
              ),
            ),
            if (banner != null) Padding(padding: const EdgeInsets.fromLTRB(16, 4, 16, 8), child: banner),
            Expanded(child: child),
          ],
        ),
      ),
      bottomNavigationBar: bottomBar ? _FloatingBar(frame: this) : null,
    );
  }
}

class BrandTile extends StatelessWidget {
  const BrandTile({super.key, required this.svg, required this.tone, this.size = 44});
  final String svg;
  final Color tone;
  final double size;

  @override
  Widget build(BuildContext context) => Container(
    width: size,
    height: size,
    decoration: BoxDecoration(color: tone, borderRadius: BorderRadius.circular(size * 0.34)),
    child: Center(child: KoraIcon(svg, size: size * 0.5, color: contrastInk(tone))),
  );
}

class _RoundButton extends StatelessWidget {
  const _RoundButton({required this.svg, required this.tooltip, required this.onTap});
  final String svg, tooltip;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Tooltip(
      message: tooltip,
      child: Material(
        color: c.surface,
        shape: const CircleBorder(),
        child: InkWell(
          customBorder: const CircleBorder(),
          onTap: onTap,
          child: SizedBox.square(dimension: 48, child: Center(child: KoraIcon(svg, size: 22, color: c.ink))),
        ),
      ),
    );
  }
}

String _initials(String name) {
  final parts = name.trim().split(RegExp(r'\s+')).where((p) => p.isNotEmpty && !p.startsWith('+')).toList();
  if (parts.isEmpty) return '•';
  return parts.take(2).map((p) => p[0].toUpperCase()).join();
}

class _AccountMenu extends StatelessWidget {
  const _AccountMenu({required this.frame, this.compact = false});
  final WorkspaceFrame frame;
  final bool compact;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final avatar = Container(
      width: compact ? 48 : 40,
      height: compact ? 48 : 40,
      alignment: Alignment.center,
      decoration: BoxDecoration(color: c.accentSoft, shape: BoxShape.circle),
      child: Text(_initials(frame.accountName), style: TextStyle(fontWeight: FontWeight.w700, color: c.ink, fontSize: compact ? 15 : 14)),
    );
    return PopupMenuButton<int>(
      tooltip: 'Account',
      offset: const Offset(0, 8),
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(20)),
      onSelected: (i) => frame.menu[i].onTap(),
      itemBuilder: (_) => [
        for (final (i, m) in frame.menu.indexed)
          PopupMenuItem(
            value: i,
            child: Row(children: [KoraIcon(m.svg, size: 18, color: c.ink), const SizedBox(width: 10), Text(m.label)]),
          ),
      ],
      child: compact
          ? avatar
          : Container(
              padding: const EdgeInsets.all(8),
              decoration: BoxDecoration(color: c.canvas, borderRadius: BorderRadius.circular(20)),
              child: Row(
                children: [
                  avatar,
                  const SizedBox(width: 10),
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(frame.accountName, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 13.5)),
                        Text(frame.accountRole, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(color: c.muted, fontSize: 12)),
                      ],
                    ),
                  ),
                  KoraIcon(KoraIcons.more, size: 18, color: c.muted),
                ],
              ),
            ),
    );
  }
}

class _Sidebar extends StatelessWidget {
  const _Sidebar({required this.frame});
  final WorkspaceFrame frame;

  @override
  Widget build(BuildContext context) => Container(
    key: const Key('workspace-sidebar'),
    width: 252,
    margin: const EdgeInsets.fromLTRB(12, 12, 4, 12),
    decoration: BoxDecoration(color: context.colors.surface, borderRadius: BorderRadius.circular(28)),
    child: _SidebarBody(frame: frame),
  );
}

class _SidebarBody extends StatelessWidget {
  const _SidebarBody({required this.frame, this.closeOnSelect = false});
  final WorkspaceFrame frame;
  final bool closeOnSelect;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Padding(
      padding: const EdgeInsets.fromLTRB(14, 20, 14, 14),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(6, 0, 6, 20),
            child: Row(
              children: [
                BrandTile(svg: frame.brandSvg, tone: frame.brandTone),
                const SizedBox(width: 12),
                Expanded(child: Text(frame.brandName, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700, letterSpacing: -0.3))),
              ],
            ),
          ),
          Expanded(
            child: ListView(
              children: [
                for (final (i, it) in frame.items.indexed)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 4),
                    child: _NavPill(
                      item: it,
                      selected: i == frame.index,
                      onTap: () {
                        if (closeOnSelect) Navigator.pop(context);
                        frame.onSelect(i);
                      },
                    ),
                  ),
              ],
            ),
          ),
          Divider(color: c.line, height: 24),
          _AccountMenu(frame: frame),
        ],
      ),
    );
  }
}

class _NavPill extends StatelessWidget {
  const _NavPill({required this.item, required this.selected, required this.onTap});
  final NavItem item;
  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final fg = selected ? c.onInk : c.muted;
    return Semantics(
      button: true,
      selected: selected,
      label: item.label,
      child: Material(
        color: selected ? c.ink : Colors.transparent,
        shape: const StadiumBorder(),
        child: InkWell(
          customBorder: const StadiumBorder(),
          onTap: onTap,
          child: Container(
            height: 48,
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: Row(
              children: [
                KoraIcon(item.svg, size: 21, color: fg, filled: false),
                const SizedBox(width: 12),
                Expanded(child: Text(item.label, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 14.5, fontWeight: selected ? FontWeight.w600 : FontWeight.w500, color: fg))),
                if (item.badge > 0)
                  Container(
                    padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 2),
                    decoration: BoxDecoration(color: selected ? c.onInk : c.accent, borderRadius: BorderRadius.circular(999)),
                    child: Text('${item.badge}', style: TextStyle(fontSize: 12, fontWeight: FontWeight.w700, color: selected ? c.ink : contrastInk(c.accent))),
                  ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

/// The phone bottom bar: the prototype's floating rounded bar without the centre button.
class _FloatingBar extends StatelessWidget {
  const _FloatingBar({required this.frame});
  final WorkspaceFrame frame;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return MediaQuery.withClampedTextScaling(
      maxScaleFactor: 1.3,
      child: SafeArea(
        minimum: const EdgeInsets.fromLTRB(12, 0, 12, 10),
        child: Container(
          key: const Key('workspace-bar'),
          height: 76,
          decoration: BoxDecoration(
            color: c.surface,
            borderRadius: BorderRadius.circular(30),
            boxShadow: [BoxShadow(color: Colors.black.withValues(alpha: 0.08), blurRadius: 24, offset: const Offset(0, -4))],
          ),
          child: Row(
            children: [
              for (final (i, it) in frame.items.indexed)
                Expanded(
                  child: Semantics(
                    button: true,
                    selected: i == frame.index,
                    label: it.label,
                    child: InkWell(
                      borderRadius: BorderRadius.circular(24),
                      onTap: () => frame.onSelect(i),
                      child: Column(
                        mainAxisAlignment: MainAxisAlignment.center,
                        children: [
                          Stack(
                            clipBehavior: Clip.none,
                            children: [
                              KoraIcon(it.svg, size: 24, color: i == frame.index ? c.ink : c.muted, strokeWidth: i == frame.index ? 2.3 : 1.7),
                              if (it.badge > 0) Positioned(right: -6, top: -4, child: Container(width: 10, height: 10, decoration: BoxDecoration(color: c.accent, shape: BoxShape.circle))),
                            ],
                          ),
                          const SizedBox(height: 3),
                          Text(it.short, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 12, color: i == frame.index ? c.ink : c.muted, fontWeight: i == frame.index ? FontWeight.w600 : FontWeight.w400)),
                        ],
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

/// A headline number with a label, an icon chip and a tone: the console's building block for overviews.
class MetricTile extends StatelessWidget {
  const MetricTile({super.key, required this.label, required this.value, required this.svg, this.tone, this.onTap, this.hint});
  final String label, value, svg;
  final String? hint;
  final Color? tone;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Material(
      color: c.surface,
      borderRadius: BorderRadius.circular(28),
      clipBehavior: Clip.antiAlias,
      child: InkWell(
        onTap: onTap,
        child: Padding(
          padding: const EdgeInsets.all(18),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Row(
                children: [
                  Container(
                    width: 36,
                    height: 36,
                    decoration: BoxDecoration(color: tone ?? c.primarySoft, borderRadius: BorderRadius.circular(12)),
                    child: Center(child: KoraIcon(svg, size: 19, color: contrastInk(tone ?? c.primarySoft))),
                  ),
                  const SizedBox(width: 10),
                  Expanded(child: Text(label, maxLines: 2, overflow: TextOverflow.ellipsis, style: TextStyle(color: c.muted, fontSize: 13.5, fontWeight: FontWeight.w500))),
                ],
              ),
              const SizedBox(height: 14),
              FittedBox(
                fit: BoxFit.scaleDown,
                alignment: Alignment.centerLeft,
                child: Text(value, style: TextStyle(fontSize: 30, fontWeight: FontWeight.w800, letterSpacing: -1, color: c.ink)),
              ),
              if (hint != null) ...[const SizedBox(height: 2), Text(hint!, style: TextStyle(color: c.muted, fontSize: 12.5))],
            ],
          ),
        ),
      ),
    );
  }
}

/// A row in a list card: tinted icon tile, title, subtitle and a trailing widget. Used for queues and "needs attention" lists.
class RowTile extends StatelessWidget {
  const RowTile({super.key, required this.svg, required this.title, this.subtitle, this.trailing, this.onTap, this.tone});
  final String svg, title;
  final String? subtitle;
  final Widget? trailing;
  final VoidCallback? onTap;
  final Color? tone;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return InkWell(
      onTap: onTap,
      child: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 18, vertical: 12),
        child: Row(
          children: [
            Container(
              width: 40,
              height: 40,
              decoration: BoxDecoration(color: tone ?? c.canvas, borderRadius: BorderRadius.circular(14)),
              child: Center(child: KoraIcon(svg, size: 20, color: tone == null ? c.ink : contrastInk(tone!))),
            ),
            const SizedBox(width: 14),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(title, style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w500)),
                  if (subtitle != null) Text(subtitle!, style: TextStyle(fontSize: 12.5, color: c.muted)),
                ],
              ),
            ),
            ?trailing,
            if (onTap != null && trailing == null) KoraIcon(KoraIcons.chevron, size: 18, color: c.muted),
          ],
        ),
      ),
    );
  }
}
