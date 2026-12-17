import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/theme/tokens.dart';
import '../rider_models.dart';

const _reasons = [
  ('customer_unreachable', 'Customer not reachable', 'No answer at the door or on the phone'),
  ('customer_refused', 'Customer refused it', 'They did not want the order'),
  ('wrong_address', 'Wrong or unknown address', 'You cannot find the place'),
  ('other', 'Something else', 'Explain in a note'),
];

/// Reports why a collected order could not be handed over. Returns true once the API accepted it.
Future<bool> showFailSheet(BuildContext context, ActiveJob job) async =>
    await showModalBottomSheet<bool>(
      useRootNavigator: true,
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (_) => _FailSheet(job: job),
    ) ??
    false;

class _FailSheet extends ConsumerStatefulWidget {
  const _FailSheet({required this.job});
  final ActiveJob job;

  @override
  ConsumerState<_FailSheet> createState() => _FailSheetState();
}

class _FailSheetState extends ConsumerState<_FailSheet> {
  final _note = TextEditingController();
  String? _reason;
  bool _busy = false;
  String? _error;

  bool get _needsNote => _reason == 'wrong_address' || _reason == 'other';
  bool get _ready => _reason != null && (!_needsNote || _note.text.trim().length >= 5);

  @override
  void dispose() {
    _note.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref
          .read(apiClientProvider)
          .post<void>('/rider/jobs/${widget.job.id}/fail', body: {'reason': _reason, 'note': _note.text.trim().isEmpty ? null : _note.text.trim()});
      if (mounted) Navigator.pop(context, true);
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return SafeArea(
      child: Padding(
        padding: EdgeInsets.fromLTRB(16, 0, 16, 16 + MediaQuery.viewInsetsOf(context).bottom),
        child: SingleChildScrollView(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Text('Could not deliver?', style: context.text.titleLarge),
              const SizedBox(height: 4),
              Text(
                'Try calling ${widget.job.customerName ?? 'the customer'} first. Report from the address: you then take the order back to ${widget.job.pharmacyName}.',
                style: TextStyle(color: c.muted),
              ),
              const SizedBox(height: 8),
              RadioGroup<String>(
                groupValue: _reason,
                onChanged: (v) => setState(() => _reason = v),
                child: Column(
                  children: [
                    for (final (value, title, hint) in _reasons) RadioListTile<String>(value: value, title: Text(title), subtitle: Text(hint)),
                  ],
                ),
              ),
              TextField(
                controller: _note,
                maxLines: 2,
                maxLength: 500,
                onChanged: (_) => setState(() {}),
                decoration: InputDecoration(labelText: _needsNote ? 'Note (required)' : 'Note (optional)', hintText: 'e.g. Gate locked, phone off'),
              ),
              if (_error != null)
                Padding(
                  padding: const EdgeInsets.only(bottom: 8),
                  child: Text(_error!, style: TextStyle(color: c.danger)),
                ),
              FilledButton(onPressed: _busy || !_ready ? null : _submit, child: Text(_busy ? 'Reporting…' : 'Report and return to pharmacy')),
            ],
          ),
        ),
      ),
    );
  }
}
