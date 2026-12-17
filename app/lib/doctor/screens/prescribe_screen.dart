import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../doctor_providers.dart';

class _Line {
  final name = TextEditingController();
  final dosage = TextEditingController();
  final qty = TextEditingController();

  void dispose() {
    name.dispose();
    dosage.dispose();
    qty.dispose();
  }
}

/// Issue an e-prescription for a consult in progress or just finished. The patient can use it at any pharmacy at once.
class PrescribeScreen extends ConsumerStatefulWidget {
  const PrescribeScreen({super.key, required this.doctorId, required this.consultId});
  final String doctorId, consultId;

  @override
  ConsumerState<PrescribeScreen> createState() => _PrescribeScreenState();
}

class _PrescribeScreenState extends ConsumerState<PrescribeScreen> {
  final _form = GlobalKey<FormState>();
  final _lines = [_Line()];
  int _validDays = 30;
  int _refills = 0;
  bool _busy = false;
  String? _error;

  static const _validChoices = [7, 14, 30, 60, 90, 180];

  @override
  void dispose() {
    for (final l in _lines) {
      l.dispose();
    }
    super.dispose();
  }

  Future<void> _send() async {
    if (!_form.currentState!.validate()) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref
          .read(apiClientProvider)
          .post<Object?>(
            '/partner/consults/${widget.consultId}/prescriptions',
            body: {
              'items': [
                for (final l in _lines)
                  {
                    'productId': null,
                    'writtenName': l.name.text.trim(),
                    'dosage': l.dosage.text.trim().isEmpty ? null : l.dosage.text.trim(),
                    'quantity': int.tryParse(l.qty.text.trim()),
                  },
              ],
              'validDays': _validDays,
              'refillsAllowed': _refills,
              'pharmacyId': null,
            },
          );
      if (!mounted) return;
      showMessage(context, 'Prescription sent to the patient.');
      context.pop();
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final patient = ref.watch(doctorConsultProvider((widget.doctorId, widget.consultId))).value?.patient;
    return Scaffold(
      appBar: AppBar(title: Text(patient == null ? 'Prescribe' : 'Prescribe for $patient')),
      body: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 640),
          child: Form(
            key: _form,
            child: ListView(
              padding: const EdgeInsets.fromLTRB(16, 8, 16, 32),
              children: [
                Text('Write each medicine as you would on paper. The pharmacist matches it to stock.', style: TextStyle(color: c.muted)),
                const SizedBox(height: 12),
                for (final (i, l) in _lines.indexed)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 12),
                    child: SurfaceCard(
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Row(
                            children: [
                              Expanded(child: Text('Medicine ${i + 1}', style: context.text.titleSmall)),
                              if (_lines.length > 1)
                                IconButton(
                                  tooltip: 'Remove',
                                  onPressed: () => setState(() => _lines.removeAt(i).dispose()),
                                  icon: const Icon(Icons.close_rounded),
                                ),
                            ],
                          ),
                          TextFormField(
                            controller: l.name,
                            decoration: const InputDecoration(labelText: 'Name and strength', hintText: 'Amlodipine 5mg tablets'),
                            validator: (v) => (v ?? '').trim().isEmpty ? 'Required' : null,
                          ),
                          const SizedBox(height: 10),
                          TextFormField(
                            controller: l.dosage,
                            decoration: const InputDecoration(labelText: 'How to take it', hintText: 'One tablet daily after food'),
                          ),
                          const SizedBox(height: 10),
                          TextFormField(
                            controller: l.qty,
                            keyboardType: TextInputType.number,
                            decoration: const InputDecoration(labelText: 'Quantity (optional)', hintText: '28'),
                            validator: (v) => (v ?? '').trim().isNotEmpty && (int.tryParse(v!.trim()) ?? 0) < 1 ? 'Enter a whole number' : null,
                          ),
                        ],
                      ),
                    ),
                  ),
                if (_lines.length < 20)
                  TextButton.icon(
                    onPressed: () => setState(() => _lines.add(_Line())),
                    icon: const Icon(Icons.add_rounded),
                    label: const Text('Add another medicine'),
                  ),
                const SizedBox(height: 8),
                const SectionHeader('Validity'),
                DropdownButtonFormField<int>(
                  initialValue: _validDays,
                  decoration: const InputDecoration(labelText: 'Valid for'),
                  items: [for (final d in _validChoices) DropdownMenuItem(value: d, child: Text('$d days'))],
                  onChanged: (v) => setState(() => _validDays = v ?? _validDays),
                ),
                const SizedBox(height: 12),
                DropdownButtonFormField<int>(
                  initialValue: _refills,
                  decoration: const InputDecoration(labelText: 'Refills allowed'),
                  items: [for (var n = 0; n <= 12; n++) DropdownMenuItem(value: n, child: Text(n == 0 ? 'None' : '$n'))],
                  onChanged: (v) => setState(() => _refills = v ?? _refills),
                ),
                if (_error != null)
                  Padding(
                    padding: const EdgeInsets.only(top: 12),
                    child: Text(_error!, style: TextStyle(color: c.danger)),
                  ),
                const SizedBox(height: 20),
                FilledButton(onPressed: _busy ? null : _send, child: Text(_busy ? 'Sending…' : 'Send prescription')),
              ],
            ),
          ),
        ),
      ),
    );
  }
}
