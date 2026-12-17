import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/actions.dart';
import '../../core/widgets/widgets.dart';
import '../lab_models.dart';
import '../lab_providers.dart';

/// The lab's catalogue: add tests, change prices, switch tests off. Price changes apply to new bookings only.
class TestsScreen extends ConsumerStatefulWidget {
  const TestsScreen({super.key, required this.labId});
  final String labId;

  @override
  ConsumerState<TestsScreen> createState() => _TestsScreenState();
}

class _TestsScreenState extends ConsumerState<TestsScreen> {
  bool _busy = false;

  Future<void> _save(CatalogueTest? existing, Map<String, Object?> body) async {
    setState(() => _busy = true);
    await runAction(
      context,
      () => existing == null
          ? ref.read(apiClientProvider).post<Object?>('/partner/labs/${widget.labId}/tests', body: body)
          : ref.read(apiClientProvider).put<void>('/partner/labs/${widget.labId}/tests/${existing.id}', body: body),
      existing == null ? 'Test added' : 'Saved',
      after: () => ref.invalidate(labTestsProvider(widget.labId)),
    );
    if (mounted) setState(() => _busy = false);
  }

  Future<void> _edit([CatalogueTest? t]) async {
    final body = await showDialog<Map<String, Object?>>(
      context: context,
      builder: (_) => _TestDialog(test: t),
    );
    if (body != null) await _save(t, body);
  }

  static Map<String, Object?> _body(CatalogueTest t, {bool? isActive}) => {
    'name': t.name,
    'sampleType': t.sampleType,
    'fastingHours': t.fastingHours,
    'turnaroundHours': t.turnaroundHours,
    'priceKobo': t.priceKobo,
    'isPackage': t.isPackage,
    'isActive': isActive ?? t.isActive,
  };

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Scaffold(
      backgroundColor: Colors.transparent,
      floatingActionButton: FloatingActionButton.extended(
        onPressed: _busy ? null : _edit,
        icon: const Icon(Icons.add_rounded),
        label: const Text('Add test'),
      ),
      body: ref
          .watch(labTestsProvider(widget.labId))
          .when(
            loading: () => const LoadingView(),
            error: (e, _) => MessageView(
              icon: Icons.wifi_off_rounded,
              title: ApiException.from(e).message,
              actionLabel: 'Try again',
              onAction: () => ref.invalidate(labTestsProvider(widget.labId)),
            ),
            data: (tests) => tests.isEmpty
                ? const MessageView(
                    icon: Icons.science_outlined,
                    title: 'No tests yet',
                    body: 'Add the tests patients can book. Prices are in naira.',
                  )
                : ListView.separated(
                    padding: const EdgeInsets.fromLTRB(16, 8, 16, 96),
                    itemCount: tests.length,
                    separatorBuilder: (_, _) => const SizedBox(height: 10),
                    itemBuilder: (_, i) {
                      final t = tests[i];
                      return SurfaceCard(
                        onTap: _busy ? null : () => _edit(t),
                        child: Row(
                          children: [
                            Expanded(
                              child: Column(
                                crossAxisAlignment: CrossAxisAlignment.start,
                                children: [
                                  Row(
                                    children: [
                                      Flexible(child: Text(t.name, style: context.text.titleMedium)),
                                      if (t.isPackage) ...[const SizedBox(width: 8), const StatusPill('Package', tone: Tone.info)],
                                    ],
                                  ),
                                  const SizedBox(height: 2),
                                  Text(
                                    [
                                      naira(t.priceKobo),
                                      t.sampleType,
                                      'results in ${t.turnaroundHours} h',
                                      if (t.fastingHours > 0) 'fast ${t.fastingHours} h',
                                    ].join(' · '),
                                    style: TextStyle(color: c.muted),
                                  ),
                                ],
                              ),
                            ),
                            Switch(
                              value: t.isActive,
                              onChanged: _busy ? null : (v) => _save(t, _body(t, isActive: v)),
                            ),
                          ],
                        ),
                      );
                    },
                  ),
          ),
    );
  }
}

class _TestDialog extends StatefulWidget {
  const _TestDialog({this.test});
  final CatalogueTest? test;

  @override
  State<_TestDialog> createState() => _TestDialogState();
}

class _TestDialogState extends State<_TestDialog> {
  final _form = GlobalKey<FormState>();
  late final _name = TextEditingController(text: widget.test?.name);
  late final _sample = TextEditingController(text: widget.test?.sampleType ?? 'Blood');
  late final _fasting = TextEditingController(text: '${widget.test?.fastingHours ?? 0}');
  late final _turnaround = TextEditingController(text: '${widget.test?.turnaroundHours ?? 24}');
  late final _price = TextEditingController(text: widget.test == null ? '' : '${widget.test!.priceKobo / 100}'.replaceAll(RegExp(r'\.0$'), ''));
  late bool _package = widget.test?.isPackage ?? false;
  late bool _active = widget.test?.isActive ?? true;

  @override
  void dispose() {
    for (final c in [_name, _sample, _fasting, _turnaround, _price]) {
      c.dispose();
    }
    super.dispose();
  }

  static String? _whole(String? v, int min, int max) {
    final n = int.tryParse((v ?? '').trim());
    return n == null || n < min || n > max ? 'Enter $min to $max' : null;
  }

  void _submit() {
    if (!_form.currentState!.validate()) return;
    Navigator.pop(context, {
      'name': _name.text.trim(),
      'sampleType': _sample.text.trim(),
      'fastingHours': int.parse(_fasting.text.trim()),
      'turnaroundHours': int.parse(_turnaround.text.trim()),
      'priceKobo': (double.parse(_price.text.trim().replaceAll(',', '')) * 100).round(),
      'isPackage': _package,
      'isActive': _active,
    });
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: Text(widget.test == null ? 'Add a test' : 'Edit test'),
    content: SizedBox(
      width: 420,
      child: Form(
        key: _form,
        child: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              TextFormField(
                controller: _name,
                decoration: const InputDecoration(labelText: 'Test name'),
                validator: (v) => (v ?? '').trim().isEmpty ? 'Required' : null,
              ),
              const SizedBox(height: 10),
              TextFormField(
                controller: _sample,
                decoration: const InputDecoration(labelText: 'Sample type'),
                validator: (v) => (v ?? '').trim().isEmpty ? 'Required' : null,
              ),
              const SizedBox(height: 10),
              TextFormField(
                controller: _price,
                keyboardType: const TextInputType.numberWithOptions(decimal: true),
                decoration: const InputDecoration(labelText: 'Price (₦)'),
                validator: (v) {
                  final n = double.tryParse((v ?? '').trim().replaceAll(',', ''));
                  return n == null || n <= 0 ? 'Enter a price above zero' : null;
                },
              ),
              const SizedBox(height: 10),
              Row(
                children: [
                  Expanded(
                    child: TextFormField(
                      controller: _turnaround,
                      keyboardType: TextInputType.number,
                      decoration: const InputDecoration(labelText: 'Results in (hours)'),
                      validator: (v) => _whole(v, 1, 720),
                    ),
                  ),
                  const SizedBox(width: 10),
                  Expanded(
                    child: TextFormField(
                      controller: _fasting,
                      keyboardType: TextInputType.number,
                      decoration: const InputDecoration(labelText: 'Fasting (hours)'),
                      validator: (v) => _whole(v, 0, 24),
                    ),
                  ),
                ],
              ),
              SwitchListTile(
                contentPadding: EdgeInsets.zero,
                title: const Text('A package of several tests'),
                value: _package,
                onChanged: (v) => setState(() => _package = v),
              ),
              SwitchListTile(
                contentPadding: EdgeInsets.zero,
                title: const Text('Patients can book it'),
                value: _active,
                onChanged: (v) => setState(() => _active = v),
              ),
            ],
          ),
        ),
      ),
    ),
    actions: [
      TextButton(onPressed: () => Navigator.pop(context), child: const Text('Back')),
      FilledButton(style: compactButton, onPressed: _submit, child: const Text('Save')),
    ],
  );
}
