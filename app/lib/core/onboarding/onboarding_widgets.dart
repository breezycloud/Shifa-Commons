import 'package:flutter/material.dart';

import '../theme/tokens.dart';
import '../widgets/kora_bar.dart';
import '../widgets/kora_icons.dart';

/// One thing to do in a checklist.
class ChecklistItem {
  const ChecklistItem({required this.label, required this.detail, required this.done, this.onTap, this.svg = KoraIcons.check});
  final String label, detail, svg;
  final bool done;
  final VoidCallback? onTap;
}

/// The checklist as a banner, or null once everything is done (so no empty gap is left behind).
Widget? getStartedBanner({required String title, required String subtitle, required List<ChecklistItem> items}) =>
    items.every((i) => i.done) ? null : ChecklistCard(title: title, subtitle: subtitle, items: items);

/// The "Get started" card shown on a workspace until everything on it is done, then it disappears.
class ChecklistCard extends StatelessWidget {
  const ChecklistCard({super.key, required this.title, required this.subtitle, required this.items, this.hideWhenDone = true});
  final String title, subtitle;
  final List<ChecklistItem> items;
  final bool hideWhenDone;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final done = items.where((i) => i.done).length;
    if (hideWhenDone && done == items.length) return const SizedBox.shrink();
    return Container(
      padding: const EdgeInsets.all(20),
      decoration: BoxDecoration(color: c.ink, borderRadius: BorderRadius.circular(28)),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Expanded(child: Text(title, style: TextStyle(fontSize: 19, fontWeight: FontWeight.w600, color: c.onInk, letterSpacing: -0.3))),
              Text('$done of ${items.length}', style: TextStyle(color: c.onInk.withValues(alpha: 0.7), fontWeight: FontWeight.w600)),
            ],
          ),
          const SizedBox(height: 2),
          Text(subtitle, style: TextStyle(color: c.onInk.withValues(alpha: 0.7), fontSize: 13.5)),
          const SizedBox(height: 14),
          Row(
            children: [
              for (var i = 0; i < items.length; i++)
                Expanded(
                  child: Container(
                    height: 6,
                    margin: EdgeInsets.only(right: i == items.length - 1 ? 0 : 6),
                    decoration: BoxDecoration(color: i < done ? c.primary : c.onInk.withValues(alpha: 0.18), borderRadius: BorderRadius.circular(3)),
                  ),
                ),
            ],
          ),
          const SizedBox(height: 6),
          for (final it in items)
            InkWell(
              borderRadius: BorderRadius.circular(16),
              onTap: it.done ? null : it.onTap,
              child: Padding(
                padding: const EdgeInsets.symmetric(vertical: 10),
                child: Row(
                  children: [
                    Container(
                      width: 30,
                      height: 30,
                      decoration: BoxDecoration(color: it.done ? c.primary : c.onInk.withValues(alpha: 0.14), shape: BoxShape.circle),
                      child: Center(child: KoraIcon(it.done ? KoraIcons.check : it.svg, size: 16, color: it.done ? contrastInk(c.primary) : c.onInk)),
                    ),
                    const SizedBox(width: 12),
                    Expanded(
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(
                            it.label,
                            style: TextStyle(color: c.onInk, fontWeight: FontWeight.w600, fontSize: 15, decoration: it.done ? TextDecoration.lineThrough : null, decorationColor: c.onInk.withValues(alpha: 0.5)),
                          ),
                          if (!it.done) Text(it.detail, style: TextStyle(color: c.onInk.withValues(alpha: 0.65), fontSize: 12.5)),
                        ],
                      ),
                    ),
                    if (!it.done && it.onTap != null) KoraIcon(KoraIcons.chevron, size: 18, color: c.onInk.withValues(alpha: 0.7)),
                  ],
                ),
              ),
            ),
        ],
      ),
    );
  }
}

/// "Details · Documents · Review" with the finished steps ticked and the current one highlighted.
class StepsHeader extends StatelessWidget {
  const StepsHeader({super.key, required this.labels, required this.current});
  final List<String> labels;

  /// Index of the step in progress; steps before it show as done, [labels].length means all done.
  final int current;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Row(
      children: [
        for (final (i, l) in labels.indexed) ...[
          if (i > 0) Expanded(child: Container(height: 2, color: i <= current ? c.primary : c.line)),
          Column(
            children: [
              Container(
                width: 32,
                height: 32,
                decoration: BoxDecoration(
                  color: i < current ? c.primary : (i == current ? c.ink : c.canvas),
                  shape: BoxShape.circle,
                  border: i > current ? Border.all(color: c.line, width: 2) : null,
                ),
                child: Center(
                  child: i < current
                      ? KoraIcon(KoraIcons.check, size: 16, color: contrastInk(c.primary))
                      : Text('${i + 1}', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 13, color: i == current ? c.onInk : c.muted)),
                ),
              ),
              const SizedBox(height: 4),
              Text(l, style: TextStyle(fontSize: 12, fontWeight: i == current ? FontWeight.w700 : FontWeight.w500, color: i <= current ? c.ink : c.muted)),
            ],
          ),
        ],
      ],
    );
  }
}

/// A rounded white card with a heading, for the sections of an onboarding screen.
class OnboardCard extends StatelessWidget {
  const OnboardCard({super.key, required this.title, this.subtitle, required this.child});
  final String title;
  final String? subtitle;
  final Widget child;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Container(
      width: double.infinity,
      padding: const EdgeInsets.all(18),
      decoration: BoxDecoration(color: c.surface, borderRadius: BorderRadius.circular(28)),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(title, style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w600)),
          if (subtitle != null) ...[const SizedBox(height: 2), Text(subtitle!, style: TextStyle(color: c.muted, fontSize: 13.5))],
          const SizedBox(height: 10),
          child,
        ],
      ),
    );
  }
}

/// The page frame onboarding screens share: round-button app bar, centred column, scrolls.
class OnboardPage extends StatelessWidget {
  const OnboardPage({super.key, required this.title, required this.children});
  final String title;
  final List<Widget> children;

  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: KoraAppBar(title: title),
    body: Center(
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 640),
        child: ListView(padding: const EdgeInsets.fromLTRB(16, 8, 16, 32), children: children),
      ),
    ),
  );
}

/// The first thing someone sees in a partner app before they have applied: why, what they will need, and the button.
class ApplyIntro extends StatelessWidget {
  const ApplyIntro({super.key, required this.svg, required this.tone, required this.title, required this.lead, required this.needs, required this.cta, required this.onApply, this.note});
  final String svg, title, lead, cta;
  final Color tone;
  final List<String> needs;
  final String? note;
  final VoidCallback onApply;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Center(
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 560),
        child: ListView(
          padding: const EdgeInsets.all(16),
          children: [
            Container(
              padding: const EdgeInsets.all(24),
              decoration: BoxDecoration(color: tone, borderRadius: BorderRadius.circular(32)),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Container(
                    width: 52,
                    height: 52,
                    decoration: const BoxDecoration(color: Colors.white, shape: BoxShape.circle),
                    child: Center(child: KoraIcon(svg, size: 26, color: const Color(0xFF131A17))),
                  ),
                  const SizedBox(height: 16),
                  Text(title, style: TextStyle(fontSize: 26, fontWeight: FontWeight.w600, letterSpacing: -0.6, height: 1.1, color: contrastInk(tone))),
                  const SizedBox(height: 8),
                  Text(lead, style: TextStyle(fontSize: 15, height: 1.4, color: contrastInk(tone))),
                ],
              ),
            ),
            const SizedBox(height: 12),
            OnboardCard(
              title: 'What you will need',
              subtitle: 'Have these to hand. You can send photos or PDFs.',
              child: Column(
                children: [
                  for (final n in needs)
                    Padding(
                      padding: const EdgeInsets.symmetric(vertical: 6),
                      child: Row(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Padding(padding: const EdgeInsets.only(top: 2), child: KoraIcon(KoraIcons.check, size: 16, color: c.success)),
                          const SizedBox(width: 10),
                          Expanded(child: Text(n, style: const TextStyle(height: 1.35))),
                        ],
                      ),
                    ),
                ],
              ),
            ),
            const SizedBox(height: 16),
            PillCta(label: cta, onPressed: onApply),
            if (note != null) ...[const SizedBox(height: 12), Text(note!, textAlign: TextAlign.center, style: TextStyle(color: c.muted, fontSize: 13, height: 1.4))],
          ],
        ),
      ),
    );
  }
}
