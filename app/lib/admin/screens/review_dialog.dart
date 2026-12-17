import 'package:flutter/material.dart';

import '../../core/onboarding/documents.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';

typedef ReviewAnswer = ({String reason, List<String> documents});

/// The reviewer's note to an applicant: what is wrong, and (optionally) which documents to send again. The applicant is told by message.
Future<ReviewAnswer?> askReview(
  BuildContext context, {
  required String title,
  required String lead,
  required String confirm,
  List<String> documentKinds = const [],
}) => showDialog<ReviewAnswer>(
  context: context,
  builder: (_) => _ReviewDialog(title: title, lead: lead, confirm: confirm, documentKinds: documentKinds),
);

class _ReviewDialog extends StatefulWidget {
  const _ReviewDialog({required this.title, required this.lead, required this.confirm, required this.documentKinds});
  final String title, lead, confirm;
  final List<String> documentKinds;

  @override
  State<_ReviewDialog> createState() => _ReviewDialogState();
}

class _ReviewDialogState extends State<_ReviewDialog> {
  final _reason = TextEditingController();
  final _picked = <String>{};
  String? _error;

  @override
  void dispose() {
    _reason.dispose();
    super.dispose();
  }

  void _submit() {
    final text = _reason.text.trim();
    if (text.length < 5) return setState(() => _error = 'Say what is wrong, in at least a few words. The applicant reads this.');
    Navigator.pop(context, (reason: text, documents: _picked.toList()));
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: Text(widget.title),
    content: SizedBox(
      width: 460,
      child: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(widget.lead, style: TextStyle(color: context.colors.muted, height: 1.4)),
            const SizedBox(height: 12),
            TextField(
              key: const Key('review-reason'),
              controller: _reason,
              maxLines: 4,
              maxLength: 500,
              decoration: InputDecoration(
                labelText: 'What the applicant is told',
                hintText: 'e.g. The premises licence photo is cut off at the bottom.',
                errorText: _error,
              ),
            ),
            if (widget.documentKinds.isNotEmpty) ...[
              const SizedBox(height: 4),
              const Text('Ask them to send again', style: TextStyle(fontWeight: FontWeight.w600)),
              for (final k in widget.documentKinds)
                CheckboxListTile(
                  key: Key('review-doc-$k'),
                  contentPadding: EdgeInsets.zero,
                  dense: true,
                  controlAffinity: ListTileControlAffinity.leading,
                  value: _picked.contains(k),
                  onChanged: (v) => setState(() => v == true ? _picked.add(k) : _picked.remove(k)),
                  title: Text(documentKindLabel(k)),
                ),
            ],
          ],
        ),
      ),
    ),
    actions: [
      TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel')),
      FilledButton(key: const Key('review-confirm'), style: compactButton, onPressed: _submit, child: Text(widget.confirm)),
    ],
  );
}
