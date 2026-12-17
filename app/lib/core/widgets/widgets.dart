import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../format.dart';
import '../theme/tokens.dart';
import 'kora_icons.dart';

/// White circular icon button from the prototype's top bars.
class RoundIconButton extends StatelessWidget {
  const RoundIconButton({super.key, this.icon, this.svg, required this.onPressed, required this.tooltip, this.size = 52, this.filled = false})
    : assert(icon != null || svg != null);

  final IconData? icon;
  final String? svg;
  final VoidCallback? onPressed;
  final String tooltip;
  final double size;
  final bool filled;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Tooltip(
      message: tooltip,
      child: Material(
        color: filled ? c.ink : c.surface,
        shape: const CircleBorder(),
        child: InkWell(
          customBorder: const CircleBorder(),
          onTap: onPressed,
          child: SizedBox.square(
            dimension: size,
            child: Center(
              child: svg != null
                  ? KoraIcon(svg!, size: 22, color: filled ? c.onInk : c.ink)
                  : Icon(icon, size: 22, color: filled ? c.onInk : c.ink),
            ),
          ),
        ),
      ),
    );
  }
}

/// Pill with a round icon well: the prototype's Upload / Order / Pharmacy / Reminder actions.
class QuickAction extends StatelessWidget {
  const QuickAction({super.key, this.icon, this.svg, required this.label, required this.onTap}) : assert(icon != null || svg != null);

  final IconData? icon;
  final String? svg;
  final String label;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Material(
      color: c.surface,
      shape: const StadiumBorder(),
      child: InkWell(
        customBorder: const StadiumBorder(),
        onTap: onTap,
        child: Padding(
          padding: const EdgeInsets.fromLTRB(4, 4, 16, 4),
          child: Row(
            children: [
              Container(
                width: 48,
                height: 48,
                decoration: BoxDecoration(color: c.canvas, shape: BoxShape.circle),
                child: Center(child: svg != null ? KoraIcon(svg!, size: 22, color: c.ink) : Icon(icon, size: 22, color: c.ink)),
              ),
              const SizedBox(width: 12),
              Flexible(
                child: Text(label, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w500), overflow: TextOverflow.ellipsis),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

enum Tone { neutral, good, warn, bad, info }

class StatusPill extends StatelessWidget {
  const StatusPill(this.label, {super.key, this.tone = Tone.neutral});

  final String label;
  final Tone tone;

  static Tone toneFor(String status) => switch (status) {
    'delivered' || 'completed' || 'approved' || 'confirmed' || 'results_ready' || 'succeeded' => Tone.good,
    'pending_payment' ||
    'needs_clarification' ||
    'disputed' ||
    'in_review' ||
    'uploaded' ||
    'held' ||
    'awaiting_payment' ||
    'delivery_failed' => Tone.warn,
    'cancelled' || 'rejected' || 'expired' || 'refunded' || 'failed' || 'no_show' => Tone.bad,
    'out_for_delivery' || 'ready' || 'accepted' || 'preparing' || 'placed' || 'processing' || 'in_progress' || 'sample_collected' => Tone.info,
    _ => Tone.neutral,
  };

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final (bg, fg) = switch (tone) {
      Tone.good => (c.success.withValues(alpha: 0.14), c.success),
      Tone.warn => (c.warning.withValues(alpha: 0.16), c.ink),
      Tone.bad => (c.dangerSoft, c.danger),
      Tone.info => (c.primarySoft, c.ink),
      Tone.neutral => (c.canvas, c.muted),
    };
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 4),
      decoration: BoxDecoration(color: bg, borderRadius: BorderRadius.circular(999)),
      child: Text(
        label,
        style: TextStyle(color: fg, fontSize: 12, fontWeight: FontWeight.w700),
      ),
    );
  }
}

/// Filled buttons are full width by default (the app's main call to action); use this inside
/// dialogs and rows of several actions.
final compactButton = FilledButton.styleFrom(minimumSize: const Size(88, 48));
final compactOutlined = OutlinedButton.styleFrom(minimumSize: const Size(88, 40));

class SectionHeader extends StatelessWidget {
  const SectionHeader(this.title, {super.key, this.action, this.onAction});

  final String title;
  final String? action;
  final VoidCallback? onAction;

  @override
  Widget build(BuildContext context) => Row(
    children: [
      Expanded(child: Text(title, style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w600))),
      if (action != null)
        TextButton(
          onPressed: onAction,
          child: Text(action!, style: TextStyle(color: context.colors.muted)),
        ),
    ],
  );
}

class SurfaceCard extends StatelessWidget {
  const SurfaceCard({super.key, required this.child, this.padding = const EdgeInsets.all(18), this.onTap, this.color});

  final Widget child;
  final EdgeInsets padding;
  final VoidCallback? onTap;
  final Color? color;

  @override
  Widget build(BuildContext context) => Material(
    color: color ?? context.colors.surface,
    borderRadius: BorderRadius.circular(Radii.card),
    clipBehavior: Clip.antiAlias,
    child: InkWell(
      onTap: onTap,
      child: Padding(padding: padding, child: child),
    ),
  );
}

class Price extends StatelessWidget {
  const Price(this.kobo, {super.key, this.size = 18});

  final int kobo;
  final double size;

  @override
  Widget build(BuildContext context) => Text(
    naira(kobo),
    style: TextStyle(fontSize: size, fontWeight: FontWeight.w800, letterSpacing: -0.3, fontFeatures: const [FontFeature.tabularFigures()]),
  );
}

/// Loading / error / empty states shared by every screen.
class LoadingView extends StatelessWidget {
  const LoadingView({super.key});

  @override
  Widget build(BuildContext context) => const Center(
    child: Padding(padding: EdgeInsets.all(32), child: CircularProgressIndicator()),
  );
}

class MessageView extends StatelessWidget {
  const MessageView({super.key, required this.icon, required this.title, this.body, this.actionLabel, this.onAction});

  final IconData icon;
  final String title;
  final String? body;
  final String? actionLabel;
  final VoidCallback? onAction;

  @override
  Widget build(BuildContext context) => Center(
    child: Padding(
      padding: const EdgeInsets.all(32),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          Icon(icon, size: 40, color: context.colors.muted),
          const SizedBox(height: 12),
          Text(title, style: context.text.titleMedium, textAlign: TextAlign.center),
          if (body != null) ...[
            const SizedBox(height: 6),
            Text(
              body!,
              style: TextStyle(color: context.colors.muted),
              textAlign: TextAlign.center,
            ),
          ],
          if (actionLabel != null) ...[const SizedBox(height: 16), OutlinedButton(onPressed: onAction, child: Text(actionLabel!))],
        ],
      ),
    ),
  );
}

void showMessage(BuildContext context, String message) => ScaffoldMessenger.of(context)
  ..hideCurrentSnackBar()
  ..showSnackBar(SnackBar(content: Text(message)));

/// Asks for a line or paragraph of text. Returns the trimmed text, or null if dismissed.
/// The dialog owns its controller, so it is disposed only after the closing animation.
Future<String?> askText(
  BuildContext context, {
  required String title,
  String? label,
  String? hint,
  String confirm = 'Confirm',
  int minLength = 1,
  int maxLength = 500,
  int maxLines = 1,
  bool digitsOnly = false,
}) => showDialog<String>(
  context: context,
  builder: (_) => _AskTextDialog(
    title: title,
    label: label,
    hint: hint,
    confirm: confirm,
    minLength: minLength,
    maxLength: maxLength,
    maxLines: maxLines,
    digitsOnly: digitsOnly,
  ),
);

class _AskTextDialog extends StatefulWidget {
  const _AskTextDialog({
    required this.title,
    this.label,
    this.hint,
    required this.confirm,
    required this.minLength,
    required this.maxLength,
    required this.maxLines,
    required this.digitsOnly,
  });
  final String title, confirm;
  final String? label, hint;
  final int minLength, maxLength, maxLines;
  final bool digitsOnly;

  @override
  State<_AskTextDialog> createState() => _AskTextDialogState();
}

class _AskTextDialogState extends State<_AskTextDialog> {
  final _field = TextEditingController();

  @override
  void dispose() {
    _field.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final ok = _field.text.trim().length >= widget.minLength;
    return AlertDialog(
      title: Text(widget.title),
      content: TextField(
        controller: _field,
        autofocus: true,
        maxLines: widget.maxLines,
        maxLength: widget.maxLength,
        keyboardType: widget.digitsOnly ? TextInputType.number : TextInputType.text,
        inputFormatters: widget.digitsOnly ? [FilteringTextInputFormatter.digitsOnly] : null,
        decoration: InputDecoration(labelText: widget.label, hintText: widget.hint),
        onChanged: (_) => setState(() {}),
        onSubmitted: ok && widget.maxLines == 1 ? (_) => Navigator.pop(context, _field.text.trim()) : null,
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('Back')),
        FilledButton(style: compactButton, onPressed: ok ? () => Navigator.pop(context, _field.text.trim()) : null, child: Text(widget.confirm)),
      ],
    );
  }
}
