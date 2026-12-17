import '../../core/widgets/kora_bar.dart';
import 'dart:typed_data';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:intl/intl.dart';
import 'package:share_plus/share_plus.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../partner_models.dart';
import '../partner_providers.dart';

/// The uploaded prescription file (JPEG, PNG or PDF), fetched with the user's session.
final rxFileProvider = FutureProvider.autoDispose.family<Uint8List, String>(
  (ref, id) => ref.read(apiClientProvider).bytes('/prescriptions/$id/file'),
);

bool _isPdf(Uint8List b) => b.length > 4 && b[0] == 0x25 && b[1] == 0x50 && b[2] == 0x44 && b[3] == 0x46; // %PDF

/// Opens a prescription file full screen (images) or in the system viewer (PDFs).
Future<void> showPrescriptionFile(BuildContext context, WidgetRef ref, String prescriptionId) async {
  try {
    final bytes = await ref.read(rxFileProvider(prescriptionId).future);
    if (!context.mounted) return;
    if (_isPdf(bytes)) {
      await SharePlus.instance.share(
        ShareParams(
          files: [XFile.fromData(bytes, mimeType: 'application/pdf', name: 'prescription.pdf')],
        ),
      );
      return;
    }
    await showDialog<void>(
      context: context,
      builder: (ctx) => Dialog.fullscreen(
        child: Scaffold(
          appBar: const KoraAppBar(title: 'Prescription'),
          body: InteractiveViewer(maxScale: 6, child: Center(child: Image.memory(bytes))),
        ),
      ),
    );
  } on ApiException catch (e) {
    if (context.mounted) showMessage(context, e.message);
  } catch (_) {
    // An e-prescription from a doctor on the platform has no uploaded file.
    if (context.mounted) showMessage(context, 'This prescription has no uploaded file (it may be an e-prescription).');
  }
}

class _Line {
  final name = TextEditingController();
  final dosage = TextEditingController();
  final quantity = TextEditingController();
  CatalogueItem? product;

  void dispose() {
    name.dispose();
    dosage.dispose();
    quantity.dispose();
  }
}

/// A licensed pharmacist reads the prescription and records what it says: prescriber, dates,
/// refills and each item. Approving lets the patient order those items here.
class RxReviewScreen extends ConsumerStatefulWidget {
  const RxReviewScreen({super.key, required this.pharmacyId, required this.prescriptionId});
  final String pharmacyId, prescriptionId;

  @override
  ConsumerState<RxReviewScreen> createState() => _RxReviewScreenState();
}

class _RxReviewScreenState extends ConsumerState<RxReviewScreen> {
  final _form = GlobalKey<FormState>();
  final _prescriber = TextEditingController();
  final _licence = TextEditingController();
  final _facility = TextEditingController();
  late DateTime _issued = watToday();
  late DateTime _validUntil = watToday().add(const Duration(days: 30));
  int _refills = 0;
  final _lines = [_Line()];
  bool _busy = false, _claimed = false;
  String? _error;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addPostFrameCallback((_) => _claim());
  }

  @override
  void dispose() {
    for (final c in [_prescriber, _licence, _facility]) {
      c.dispose();
    }
    for (final l in _lines) {
      l.dispose();
    }
    super.dispose();
  }

  /// Marks it "in review" so colleagues do not review the same prescription.
  Future<void> _claim() async {
    final p = await ref.read(pharmacyProvider(widget.pharmacyId).future);
    if (p == null || !p.canReviewRx || _claimed) return;
    _claimed = true;
    try {
      await ref.read(apiClientProvider).post<void>('/partner/prescriptions/${widget.prescriptionId}/start-review');
      ref.invalidate(rxQueueProvider(widget.pharmacyId));
    } on ApiException {
      // Already in review by a colleague (or by this pharmacist): reviewing can continue.
    }
  }

  Future<void> _decide(String action, String done, {Map<String, Object?>? body}) async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref.read(apiClientProvider).post<void>('/partner/prescriptions/${widget.prescriptionId}/$action', body: body);
      ref.invalidate(rxQueueProvider(widget.pharmacyId));
      if (!mounted) return;
      showMessage(context, done);
      context.go('/p/${widget.pharmacyId}/prescriptions');
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _approve() async {
    if (!_form.currentState!.validate()) return;
    final f = DateFormat('yyyy-MM-dd');
    await _decide(
      'approve',
      'Approved. The patient can now order.',
      body: {
        'prescriberName': _prescriber.text.trim(),
        'prescriberLicence': _licence.text.trim().isEmpty ? null : _licence.text.trim(),
        'facility': _facility.text.trim().isEmpty ? null : _facility.text.trim(),
        'issuedOn': f.format(_issued),
        'validUntil': f.format(_validUntil),
        'refillsAllowed': _refills,
        'items': [
          for (final l in _lines)
            {
              'writtenName': l.name.text.trim(),
              'productId': l.product?.productId,
              'dosage': l.dosage.text.trim().isEmpty ? null : l.dosage.text.trim(),
              'quantity': int.tryParse(l.quantity.text.trim()),
            },
        ],
      },
    );
  }

  Future<void> _decline(String action) async {
    final reason = await askText(
      context,
      title: action == 'reject' ? 'Reject prescription' : 'Ask the patient',
      hint: action == 'reject' ? 'e.g. Prescription expired in March' : 'e.g. The photo is blurred. Please retake it in good light.',
      confirm: action == 'reject' ? 'Reject' : 'Send',
      minLength: 5,
      maxLines: 3,
    );
    if (reason == null) return;
    await _decide(
      action,
      action == 'reject' ? 'Rejected. The patient has been told why.' : 'Sent. The patient will upload again.',
      body: {'reason': reason},
    );
  }

  Future<void> _pickDate({required bool issued}) async {
    final today = watToday();
    final picked = await showDatePicker(
      context: context,
      initialDate: issued ? _issued : _validUntil,
      firstDate: issued ? today.subtract(const Duration(days: 365)) : _issued,
      lastDate: issued ? today : DateTime(_issued.year + 1, _issued.month, _issued.day),
    );
    if (picked == null) return;
    setState(() {
      if (issued) {
        _issued = picked;
        if (_validUntil.isBefore(_issued)) _validUntil = _issued.add(const Duration(days: 30));
      } else {
        _validUntil = picked;
      }
    });
  }

  Future<void> _linkProduct(_Line line) async {
    final chosen = await showModalBottomSheet<CatalogueItem>(
      useRootNavigator: true,
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (_) => ProductPicker(pharmacyId: widget.pharmacyId, initialQuery: line.name.text),
    );
    if (chosen != null) {
      setState(() {
        line.product = chosen;
        if (line.name.text.trim().isEmpty) line.name.text = chosen.name;
      });
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final canReview = ref.watch(pharmacyProvider(widget.pharmacyId)).value?.canReviewRx ?? false;
    final wide = MediaQuery.sizeOf(context).width >= 1000;
    final file = _FilePane(prescriptionId: widget.prescriptionId);
    final form = canReview
        ? _reviewForm(c)
        : const MessageView(icon: Icons.lock_outline_rounded, title: 'A pharmacist must review this prescription');

    return Scaffold(
      appBar: AppBar(
        title: const Text('Review prescription'),
        leading: BackButton(onPressed: () => context.go('/p/${widget.pharmacyId}/prescriptions')),
      ),
      body: wide
          ? Row(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                Expanded(
                  flex: 5,
                  child: Padding(padding: const EdgeInsets.all(16), child: file),
                ),
                Expanded(flex: 4, child: form),
              ],
            )
          : ListView(
              children: [
                SizedBox(
                  height: 360,
                  child: Padding(padding: const EdgeInsets.all(16), child: file),
                ),
                if (canReview) _reviewFields(c) else form,
              ],
            ),
    );
  }

  Widget _reviewForm(AppColors c) => SingleChildScrollView(child: _reviewFields(c));

  Widget _reviewFields(AppColors c) {
    final fmt = DateFormat('d MMM yyyy');
    return Form(
      key: _form,
      child: Padding(
        padding: const EdgeInsets.fromLTRB(16, 16, 16, 32),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            const SectionHeader('Prescriber'),
            TextFormField(
              controller: _prescriber,
              decoration: const InputDecoration(labelText: 'Prescriber name'),
              validator: (v) => (v ?? '').trim().isEmpty ? 'Required' : null,
            ),
            const SizedBox(height: 10),
            TextFormField(
              controller: _licence,
              decoration: const InputDecoration(labelText: 'MDCN folio (if written)'),
            ),
            const SizedBox(height: 10),
            TextFormField(
              controller: _facility,
              decoration: const InputDecoration(labelText: 'Hospital or clinic (if written)'),
            ),
            const SizedBox(height: 16),
            Row(
              children: [
                Expanded(
                  child: _DateTile(label: 'Issued', value: fmt.format(_issued), onTap: () => _pickDate(issued: true)),
                ),
                const SizedBox(width: 10),
                Expanded(
                  child: _DateTile(label: 'Valid until', value: fmt.format(_validUntil), onTap: () => _pickDate(issued: false)),
                ),
              ],
            ),
            const SizedBox(height: 10),
            Row(
              children: [
                const Expanded(child: Text('Refills allowed')),
                IconButton(onPressed: _refills == 0 ? null : () => setState(() => _refills--), icon: const Icon(Icons.remove_circle_outline)),
                Text('$_refills', style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700)),
                IconButton(onPressed: _refills == 12 ? null : () => setState(() => _refills++), icon: const Icon(Icons.add_circle_outline)),
              ],
            ),
            const SizedBox(height: 16),
            const SectionHeader('Items as written'),
            for (final (i, l) in _lines.indexed)
              Padding(
                key: ObjectKey(l),
                padding: const EdgeInsets.only(bottom: 12),
                child: SurfaceCard(
                  padding: const EdgeInsets.all(12),
                  child: Column(
                    children: [
                      Row(
                        children: [
                          Expanded(
                            child: TextFormField(
                              controller: l.name,
                              decoration: InputDecoration(labelText: 'Item ${i + 1}', hintText: 'e.g. Amlodipine 5mg tabs'),
                              validator: (v) => (v ?? '').trim().isEmpty ? 'Required' : null,
                            ),
                          ),
                          if (_lines.length > 1)
                            IconButton(
                              tooltip: 'Remove item',
                              onPressed: () {
                                final removed = _lines.removeAt(i);
                                setState(() {});
                                WidgetsBinding.instance.addPostFrameCallback((_) => removed.dispose()); // fields still hold it this frame
                              },
                              icon: const Icon(Icons.close_rounded),
                            ),
                        ],
                      ),
                      Row(
                        children: [
                          Expanded(
                            flex: 3,
                            child: TextFormField(
                              controller: l.dosage,
                              decoration: const InputDecoration(labelText: 'Dosage', hintText: '1 tab daily'),
                            ),
                          ),
                          const SizedBox(width: 10),
                          Expanded(
                            child: TextFormField(
                              controller: l.quantity,
                              keyboardType: TextInputType.number,
                              decoration: const InputDecoration(labelText: 'Qty'),
                              validator: (v) => (v ?? '').trim().isEmpty || int.tryParse(v!.trim()) != null ? null : 'Number',
                            ),
                          ),
                        ],
                      ),
                      Align(
                        alignment: Alignment.centerLeft,
                        child: TextButton.icon(
                          onPressed: () => _linkProduct(l),
                          icon: Icon(l.product == null ? Icons.link_rounded : Icons.check_circle_rounded, size: 18),
                          label: Text(l.product == null ? 'Match to a catalogue product' : l.product!.name),
                        ),
                      ),
                    ],
                  ),
                ),
              ),
            TextButton.icon(onPressed: () => setState(() => _lines.add(_Line())), icon: const Icon(Icons.add_rounded), label: const Text('Add item')),
            if (_error != null)
              Padding(
                padding: const EdgeInsets.only(top: 8),
                child: Text(_error!, style: TextStyle(color: c.danger)),
              ),
            const SizedBox(height: 16),
            FilledButton.icon(onPressed: _busy ? null : _approve, icon: const Icon(Icons.verified_outlined), label: const Text('Approve')),
            const SizedBox(height: 10),
            Row(
              children: [
                Expanded(
                  child: OutlinedButton(onPressed: _busy ? null : () => _decline('clarify'), child: const Text('Ask for a clearer copy')),
                ),
                const SizedBox(width: 10),
                Expanded(
                  child: OutlinedButton(onPressed: _busy ? null : () => _decline('reject'), child: const Text('Reject')),
                ),
              ],
            ),
            const SizedBox(height: 10),
            Text(
              'Approving records you as the reviewing pharmacist. Matching items to products lets the patient order them in one tap.',
              style: TextStyle(color: c.muted, fontSize: 12),
            ),
          ],
        ),
      ),
    );
  }
}

class _DateTile extends StatelessWidget {
  const _DateTile({required this.label, required this.value, required this.onTap});
  final String label, value;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) => SurfaceCard(
    padding: const EdgeInsets.all(12),
    onTap: onTap,
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(label, style: TextStyle(color: context.colors.muted, fontSize: 12)),
        Text(value, style: const TextStyle(fontWeight: FontWeight.w600)),
      ],
    ),
  );
}

class _FilePane extends ConsumerWidget {
  const _FilePane({required this.prescriptionId});
  final String prescriptionId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    return ClipRRect(
      borderRadius: BorderRadius.circular(Radii.card),
      child: ColoredBox(
        color: c.surface,
        child: ref
            .watch(rxFileProvider(prescriptionId))
            .when(
              loading: () => const LoadingView(),
              error: (e, _) => MessageView(icon: Icons.broken_image_outlined, title: ApiException.from(e).message),
              data: (bytes) => _isPdf(bytes)
                  ? MessageView(
                      icon: Icons.picture_as_pdf_outlined,
                      title: 'PDF prescription',
                      actionLabel: 'Open',
                      onAction: () => showPrescriptionFile(context, ref, prescriptionId),
                    )
                  : InteractiveViewer(
                      maxScale: 6,
                      child: Center(child: Image.memory(bytes, fit: BoxFit.contain)),
                    ),
            ),
      ),
    );
  }
}

/// Searches the full catalogue (not just this pharmacy's stock).
class ProductPicker extends ConsumerStatefulWidget {
  const ProductPicker({super.key, required this.pharmacyId, this.initialQuery = '', this.unlistedOnly = false});
  final String pharmacyId, initialQuery;
  final bool unlistedOnly;

  @override
  ConsumerState<ProductPicker> createState() => _ProductPickerState();
}

class _ProductPickerState extends ConsumerState<ProductPicker> {
  late final _q = TextEditingController(text: widget.initialQuery);
  late String _query = widget.initialQuery;

  @override
  void dispose() {
    _q.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final results = ref.watch(catalogueProvider((widget.pharmacyId, _query)));
    return SafeArea(
      child: SizedBox(
        height: MediaQuery.sizeOf(context).height * 0.75,
        child: Padding(
          padding: EdgeInsets.fromLTRB(16, 0, 16, 16 + MediaQuery.viewInsetsOf(context).bottom),
          child: Column(
            children: [
              TextField(
                controller: _q,
                autofocus: true,
                decoration: const InputDecoration(prefixIcon: Icon(Icons.search_rounded), hintText: 'Search the catalogue'),
                onSubmitted: (v) => setState(() => _query = v),
                onChanged: (v) {
                  if (v.length >= 3 || v.isEmpty) setState(() => _query = v);
                },
              ),
              const SizedBox(height: 8),
              Expanded(
                child: results.when(
                  skipLoadingOnReload: true,
                  loading: () => const LoadingView(),
                  error: (e, _) => Text(ApiException.from(e).message, style: TextStyle(color: c.danger)),
                  data: (list) {
                    final shown = widget.unlistedOnly ? list.where((p) => !p.listed).toList() : list;
                    if (shown.isEmpty) {
                      return Center(
                        child: Text('No matching products.', style: TextStyle(color: c.muted)),
                      );
                    }
                    return ListView(
                      children: [
                        for (final p in shown)
                          ListTile(
                            title: Text(p.name),
                            subtitle: Text(
                              [
                                if (p.packSize != null) p.packSize!,
                                if (p.rxRequired) 'Prescription only',
                                if (p.listed) 'In your stock list',
                              ].join(' · '),
                            ),
                            onTap: () => Navigator.pop(context, p),
                          ),
                      ],
                    );
                  },
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}
