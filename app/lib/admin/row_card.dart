import 'package:flutter/material.dart';

import '../core/theme/tokens.dart';
import '../core/widgets/widgets.dart';

/// One item of an operations list, as a card: an optional leading mark, a title with a quieter line under it, and the actions on the right
/// (below the text on narrow screens, so buttons never squeeze the words).
class RowCard extends StatelessWidget {
  const RowCard({super.key, required this.title, this.subtitle, this.leading, this.trailing, this.onTap});
  final Widget title;
  final Widget? subtitle, leading, trailing;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final identity = Row(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        if (leading != null) ...[Padding(padding: const EdgeInsets.only(top: 6, right: 14), child: leading)],
        Expanded(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              DefaultTextStyle.merge(
                style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 16),
                child: title,
              ),
              if (subtitle != null)
                Padding(
                  padding: const EdgeInsets.only(top: 4),
                  child: DefaultTextStyle.merge(
                    style: TextStyle(color: c.muted, fontSize: 13.5, height: 1.4),
                    child: subtitle!,
                  ),
                ),
            ],
          ),
        ),
      ],
    );
    return SurfaceCard(
      padding: const EdgeInsets.all(16),
      onTap: onTap,
      child: LayoutBuilder(
        builder: (context, box) {
          if (trailing == null) return identity;
          return box.maxWidth < 560
              ? Column(crossAxisAlignment: CrossAxisAlignment.start, children: [identity, const SizedBox(height: 12), trailing!])
              : Row(
                  crossAxisAlignment: CrossAxisAlignment.center,
                  children: [
                    Expanded(child: identity),
                    const SizedBox(width: 16),
                    trailing!,
                  ],
                );
        },
      ),
    );
  }
}

/// The kind of thing shown (pharmacies, doctors, labs; refunds, webhooks…): one solid pill marks the open tab. Smaller and calmer than the
/// big buttons, so the filters under it can sit beside it without competing.
class PillTabs extends StatelessWidget {
  const PillTabs({super.key, required this.labels, this.onTap});
  final List<String> labels;
  final ValueChanged<int>? onTap;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Padding(
      padding: const EdgeInsets.fromLTRB(24, 4, 24, 6),
      child: Align(
        alignment: Alignment.centerLeft,
        child: TabBar(
          isScrollable: true,
          tabAlignment: TabAlignment.start,
          onTap: onTap,
          padding: EdgeInsets.zero,
          dividerColor: Colors.transparent,
          indicator: ShapeDecoration(shape: const StadiumBorder(), color: c.ink),
          indicatorSize: TabBarIndicatorSize.tab,
          indicatorPadding: EdgeInsets.zero,
          splashBorderRadius: BorderRadius.circular(20),
          labelColor: c.onInk,
          unselectedLabelColor: c.ink,
          labelStyle: const TextStyle(fontSize: 14, fontWeight: FontWeight.w600),
          unselectedLabelStyle: const TextStyle(fontSize: 14, fontWeight: FontWeight.w500),
          labelPadding: const EdgeInsets.symmetric(horizontal: 18),
          tabs: [for (final l in labels) Tab(height: 38, text: l)],
        ),
      ),
    );
  }
}

/// A row of small filters (status, range…): the chosen one is tinted, never solid, so it reads as a filter and not as another tab.
class FilterChips<T> extends StatelessWidget {
  const FilterChips({super.key, required this.options, required this.selected, required this.onSelected});
  final List<(T, String)> options;
  final T selected;
  final ValueChanged<T> onSelected;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return SizedBox(
      height: 44,
      child: ListView(
        scrollDirection: Axis.horizontal,
        padding: const EdgeInsets.fromLTRB(24, 4, 24, 8),
        children: [
          for (final (value, label) in options)
            Padding(
              padding: const EdgeInsets.only(right: 8),
              child: Semantics(
                button: true,
                selected: value == selected,
                child: Material(
                  color: value == selected ? c.primarySoft : c.surface,
                  shape: StadiumBorder(side: BorderSide(color: value == selected ? c.primary : c.line)),
                  child: InkWell(
                    customBorder: const StadiumBorder(),
                    onTap: () => onSelected(value),
                    child: Padding(
                      padding: const EdgeInsets.symmetric(horizontal: 14),
                      child: Center(
                        child: Text(
                          label,
                          style: TextStyle(fontSize: 13.5, fontWeight: value == selected ? FontWeight.w600 : FontWeight.w500, color: c.ink),
                        ),
                      ),
                    ),
                  ),
                ),
              ),
            ),
        ],
      ),
    );
  }
}
