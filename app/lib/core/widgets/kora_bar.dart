import 'package:flutter/material.dart';
import 'package:go_router/go_router.dart';

import '../theme/tokens.dart';
import 'kora_icons.dart';
import 'widgets.dart';

/// The prototype's top bar: a round white back button, the title centred (19 / 600) and an optional round action.
class KoraAppBar extends StatelessWidget implements PreferredSizeWidget {
  const KoraAppBar({super.key, required this.title, this.action, this.actionSvg, this.actionTooltip, this.onAction, this.showBack = true, this.actions});

  final String title;
  final bool showBack;

  /// A single round action in the prototype's style; for anything else pass [actions].
  final IconData? action;
  final String? actionSvg;
  final String? actionTooltip;
  final VoidCallback? onAction;
  final List<Widget>? actions;

  @override
  Size get preferredSize => const Size.fromHeight(76);

  @override
  Widget build(BuildContext context) {
    final trailing = actions ?? [if (action != null || actionSvg != null) RoundIconButton(icon: action, svg: actionSvg, onPressed: onAction, tooltip: actionTooltip ?? title)];
    final back = showBack;
    return SafeArea(
      bottom: false,
      child: Padding(
        padding: const EdgeInsets.fromLTRB(16, 12, 16, 8),
        child: SizedBox(
          height: 56,
          child: Row(
            children: [
              SizedBox(
                width: 52,
                child: back ? RoundIconButton(svg: KoraIcons.back, onPressed: () => context.canPop() ? context.pop() : context.go('/'), tooltip: 'Back') : null,
              ),
              Expanded(
                child: Text(
                  title,
                  textAlign: TextAlign.center,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: TextStyle(fontSize: 19, fontWeight: FontWeight.w600, color: context.colors.ink),
                ),
              ),
              SizedBox(width: 52, child: Row(mainAxisAlignment: MainAxisAlignment.end, children: trailing)),
            ],
          ),
        ),
      ),
    );
  }
}

/// The small uppercase tracked label that sits above card titles.
class Eyebrow extends StatelessWidget {
  const Eyebrow(this.text, {super.key, this.color});

  final String text;
  final Color? color;

  @override
  Widget build(BuildContext context) => Text(
    text.toUpperCase(),
    style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600, letterSpacing: 0.9, color: color ?? context.colors.muted),
  );
}

/// The 58 px ink pill used for a screen's main action.
class PillCta extends StatelessWidget {
  const PillCta({super.key, required this.label, required this.onPressed, this.svg, this.loading = false});

  final String label;
  final VoidCallback? onPressed;
  final String? svg;
  final bool loading;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return SizedBox(
      height: 58,
      child: Material(
        color: onPressed == null ? c.ink.withValues(alpha: 0.4) : c.ink,
        shape: const StadiumBorder(),
        child: InkWell(
          customBorder: const StadiumBorder(),
          onTap: loading ? null : onPressed,
          child: Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: Center(
              child: loading
                  ? SizedBox.square(dimension: 22, child: CircularProgressIndicator(strokeWidth: 2.4, color: c.onInk))
                  : Row(
                      mainAxisSize: MainAxisSize.min,
                      children: [
                        if (svg != null) ...[KoraIcon(svg!, size: 20, color: c.onInk), const SizedBox(width: 10)],
                        Flexible(
                          child: Text(
                            label,
                            maxLines: 1,
                            overflow: TextOverflow.ellipsis,
                            style: TextStyle(fontSize: 16, fontWeight: FontWeight.w600, color: c.onInk),
                          ),
                        ),
                      ],
                    ),
            ),
          ),
        ),
      ),
    );
  }
}

/// A selectable pill: ink when selected, white otherwise (the prototype's filters and segmented controls).
class KoraChip extends StatelessWidget {
  const KoraChip({super.key, required this.label, required this.selected, required this.onTap});

  final String label;
  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Semantics(
      button: true,
      selected: selected,
      child: Material(
        color: selected ? c.ink : c.surface,
        shape: const StadiumBorder(),
        child: InkWell(
          customBorder: const StadiumBorder(),
          onTap: onTap,
          child: Padding(
            padding: const EdgeInsets.symmetric(horizontal: 18, vertical: 12),
            child: Text(label, style: TextStyle(fontSize: 14, fontWeight: FontWeight.w600, color: selected ? c.onInk : c.ink)),
          ),
        ),
      ),
    );
  }
}
