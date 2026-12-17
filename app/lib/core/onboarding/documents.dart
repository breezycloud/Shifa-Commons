import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:file_picker/file_picker.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:share_plus/share_plus.dart';

import '../api/api_client.dart';
import '../api/api_error.dart';
import '../api/models.dart';
import '../format.dart';
import '../theme/tokens.dart';
import '../widgets/actions.dart';
import '../widgets/kora_bar.dart';
import '../widgets/kora_icons.dart';
import '../widgets/widgets.dart';

class ApplicantDocument {
  ApplicantDocument({required this.id, required this.kind, required this.fileName, required this.contentType, required this.sizeBytes, required this.uploadedAt});
  final String id, kind, fileName, contentType;
  final int sizeBytes;
  final DateTime uploadedAt;

  bool get isPdf => contentType == 'application/pdf';

  factory ApplicantDocument.fromJson(Json j) => ApplicantDocument(
    id: j['id'] as String,
    kind: j['kind'] as String,
    fileName: j['fileName'] as String,
    contentType: j['contentType'] as String,
    sizeBytes: (j['sizeBytes'] as num).toInt(),
    uploadedAt: DateTime.parse(j['uploadedAt'] as String),
  );
}

/// What the reviewer last said about an application: sent back for a fix (`needs_changes`) or turned down (`rejected`).
class ApplicationReview {
  ApplicationReview({required this.decision, this.reason, required this.documentKinds, required this.at});
  final String decision;
  final String? reason;
  final List<String> documentKinds;
  final DateTime at;

  bool get needsChanges => decision == 'needs_changes';
  bool get rejected => decision == 'rejected';

  factory ApplicationReview.fromJson(Json j) => ApplicationReview(
    decision: j['decision'] as String,
    reason: j['reason'] as String?,
    documentKinds: [for (final k in (j['documentKinds'] as List? ?? const [])) k as String],
    at: DateTime.parse(j['at'] as String),
  );
}

/// What has been sent, which kinds can be sent, and which of them are needed for a review.
class ApplicantDocuments {
  ApplicantDocuments({required this.kinds, required this.required, required this.items, this.review});
  final List<String> kinds, required;
  final List<ApplicantDocument> items;
  final ApplicationReview? review;

  bool has(String kind) => items.any((d) => d.kind == kind);
  List<String> get missing => [for (final k in required) if (!has(k)) k];
  bool get complete => missing.isEmpty;

  factory ApplicantDocuments.fromJson(Json j) => ApplicantDocuments(
    kinds: [for (final k in j['kinds'] as List) k as String],
    required: [for (final k in j['required'] as List) k as String],
    items: [for (final i in j['items'] as List) ApplicantDocument.fromJson(i as Json)],
    review: j['review'] == null ? null : ApplicationReview.fromJson(j['review'] as Json),
  );
}

/// Documents for one owner, read from `<basePath>/documents` (e.g. `/partner/pharmacies/<id>`).
final applicantDocumentsProvider = FutureProvider.autoDispose.family<ApplicantDocuments, String>(
  (ref, basePath) async => ApplicantDocuments.fromJson(await ref.read(apiClientProvider).get<Map<String, dynamic>>('$basePath/documents')),
);

class PickedDocument {
  const PickedDocument(this.name, this.bytes);
  final String name;
  final Uint8List bytes;
}

/// Opens the system file picker for a PDF or a photo. Replaced in tests.
final documentPickerProvider = Provider<Future<PickedDocument?> Function()>((ref) {
  return () async {
    final file = await FilePicker.pickFile(type: FileType.custom, allowedExtensions: ['pdf', 'jpg', 'jpeg', 'png']);
    return file == null ? null : PickedDocument(file.name, await file.readAsBytes());
  };
});

String documentKindLabel(String kind) => switch (kind) {
  'cac_certificate' => 'CAC certificate',
  'pcn_premises_licence' => 'PCN premises licence',
  'superintendent_licence' => 'Superintendent pharmacist\'s licence',
  'mlscn_licence' => 'MLSCN laboratory licence',
  'lead_scientist_licence' => 'Lead scientist\'s licence',
  'mdcn_licence' => 'MDCN licence',
  'practising_certificate' => 'Annual practising certificate',
  'id_document' => 'Photo ID',
  'drivers_licence' => 'Driver\'s licence',
  'vehicle_papers' => 'Vehicle papers',
  _ => kind.replaceAll('_', ' '),
};

String documentKindHint(String kind) => switch (kind) {
  'cac_certificate' => 'Certificate of incorporation or business name registration',
  'pcn_premises_licence' => 'The current premises licence from the Pharmacists Council',
  'superintendent_licence' => 'The superintendent pharmacist\'s current licence to practise',
  'mlscn_licence' => 'Your current laboratory licence',
  'lead_scientist_licence' => 'The lead medical laboratory scientist\'s licence',
  'mdcn_licence' => 'Full registration with the Medical and Dental Council',
  'practising_certificate' => 'This year\'s practising certificate, if you have it',
  'id_document' => 'National ID, passport or voter\'s card. Your name must be readable',
  'drivers_licence' => 'A valid driver\'s licence for your vehicle',
  'vehicle_papers' => 'Registration papers, if the vehicle is yours',
  _ => '',
};

String _size(int bytes) => bytes < 1024 * 1024 ? '${(bytes / 1024).ceil()} KB' : '${(bytes / (1024 * 1024)).toStringAsFixed(1)} MB';

/// Opens a document: a PDF goes to the system share sheet, a photo opens full screen.
Future<void> showDocumentFile(BuildContext context, WidgetRef ref, String path, {required String title, String? fileName, bool pdf = false}) async {
  try {
    final bytes = await ref.read(apiClientProvider).bytes(path);
    if (!context.mounted) return;
    if (pdf) {
      await SharePlus.instance.share(ShareParams(files: [XFile.fromData(bytes, mimeType: 'application/pdf', name: fileName ?? 'document.pdf')]));
      return;
    }
    await showDialog<void>(
      context: context,
      builder: (ctx) => Dialog.fullscreen(
        child: Scaffold(
          appBar: KoraAppBar(title: title),
          body: InteractiveViewer(maxScale: 6, child: Center(child: Image.memory(bytes, fit: BoxFit.contain))),
        ),
      ),
    );
  } on ApiException catch (e) {
    if (context.mounted) showMessage(context, e.message);
  }
}

/// The list of documents asked for, with a way to send, view and remove each. Used by an applicant (pharmacy, lab, doctor, rider)
/// on their own application; [adminReview] turns it into the reviewer's read-only view.
class DocumentsPanel extends ConsumerStatefulWidget {
  const DocumentsPanel({super.key, this.basePath = '', this.adminOwnerKind, this.adminOwnerId});

  /// `/partner/pharmacies/<id>`, `/partner/labs/<id>`, `/partner/doctors/<id>` or `/rider/profile`.
  final String basePath;

  /// Set both to show the reviewer's read-only view of someone else's documents.
  final String? adminOwnerKind, adminOwnerId;

  bool get adminReview => adminOwnerKind != null;

  @override
  ConsumerState<DocumentsPanel> createState() => _DocumentsPanelState();
}

class _DocumentsPanelState extends ConsumerState<DocumentsPanel> {
  final _busy = <String>{};

  String get _listKey => widget.adminReview ? '/admin/applicant-documents?ownerKind=${widget.adminOwnerKind}&ownerId=${widget.adminOwnerId}' : widget.basePath;

  Future<void> _send(String kind) async {
    final picked = await ref.read(documentPickerProvider)();
    if (picked == null || !mounted) return;
    setState(() => _busy.add(kind));
    try {
      await ref.read(apiClientProvider).upload<Object?>(
        '${widget.basePath}/documents',
        FormData.fromMap({'kind': kind, 'file': MultipartFile.fromBytes(picked.bytes, filename: picked.name)}),
      );
      ref.invalidate(applicantDocumentsProvider(widget.basePath));
      if (mounted) showMessage(context, 'Sent. ${documentKindLabel(kind)} is with the reviewer.');
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _busy.remove(kind));
    }
  }

  Future<void> _remove(ApplicantDocument d) async {
    final sure = await confirm(context, title: 'Remove this document?', body: '${documentKindLabel(d.kind)} (${d.fileName}). You can send it again.', yes: 'Remove');
    if (!sure || !mounted) return;
    try {
      await ref.read(apiClientProvider).delete<void>('${widget.basePath}/documents/${d.id}');
      ref.invalidate(applicantDocumentsProvider(widget.basePath));
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final docs = widget.adminReview ? ref.watch(adminDocumentsProvider(_listKey)) : ref.watch(applicantDocumentsProvider(widget.basePath));
    return docs.when(
      loading: () => const Padding(padding: EdgeInsets.all(24), child: LoadingView()),
      error: (e, _) => Padding(padding: const EdgeInsets.all(16), child: Text(ApiException.from(e).message, style: TextStyle(color: c.danger))),
      data: (d) {
        final flagged = d.review?.needsChanges == true ? d.review!.documentKinds.toSet() : const <String>{};
        final extras = d.kinds.where((k) => !d.required.contains(k) && !flagged.contains(k)).toList();
        final asked = [...d.required.where(flagged.contains), ...flagged.where((k) => !d.required.contains(k))];
        final listed = [...asked, ...d.required.where((k) => !flagged.contains(k))];
        Widget row(String kind, {required bool required}) {
          final sent = d.items.where((x) => x.kind == kind).toList();
          return Padding(
            padding: const EdgeInsets.symmetric(vertical: 10),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Container(
                      width: 28,
                      height: 28,
                      decoration: BoxDecoration(color: sent.isNotEmpty ? c.success.withValues(alpha: 0.18) : c.canvas, shape: BoxShape.circle),
                      child: Center(child: KoraIcon(sent.isNotEmpty ? KoraIcons.check : KoraIcons.doc, size: 15, color: sent.isNotEmpty ? c.success : c.muted)),
                    ),
                    const SizedBox(width: 12),
                    Expanded(
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(documentKindLabel(kind), style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 15)),
                          if (!widget.adminReview && documentKindHint(kind).isNotEmpty) Text(documentKindHint(kind), style: TextStyle(color: c.muted, fontSize: 12.5)),
                        ],
                      ),
                    ),
                    if (flagged.contains(kind)) const StatusPill('Reviewer asked for this', tone: Tone.bad) else if (required && sent.isEmpty) const StatusPill('Needed', tone: Tone.warn),
                    if (!required && sent.isEmpty && widget.adminReview) Text('Not sent', style: TextStyle(color: c.muted, fontSize: 12.5)),
                  ],
                ),
                for (final x in sent)
                  Padding(
                    padding: const EdgeInsets.only(left: 40, top: 6),
                    child: Row(
                      children: [
                        Expanded(child: Text('${x.fileName} · ${_size(x.sizeBytes)} · ${watDate(x.uploadedAt)}', style: TextStyle(color: c.muted, fontSize: 12.5), overflow: TextOverflow.ellipsis)),
                        TextButton(
                          onPressed: () => showDocumentFile(
                            context,
                            ref,
                            widget.adminReview ? '/admin/applicant-documents/${x.id}/file' : '${widget.basePath}/documents/${x.id}/file',
                            title: documentKindLabel(x.kind),
                            fileName: x.fileName,
                            pdf: x.isPdf,
                          ),
                          child: const Text('View'),
                        ),
                        if (!widget.adminReview) TextButton(onPressed: () => _remove(x), child: Text('Remove', style: TextStyle(color: c.danger))),
                      ],
                    ),
                  ),
                if (!widget.adminReview)
                  Padding(
                    padding: const EdgeInsets.only(left: 40, top: 6),
                    child: Align(
                      alignment: Alignment.centerLeft,
                      child: _busy.contains(kind)
                          ? const SizedBox.square(dimension: 22, child: CircularProgressIndicator(strokeWidth: 2.4))
                          : OutlinedButton.icon(
                              style: OutlinedButton.styleFrom(minimumSize: const Size(0, 44)),
                              onPressed: () => _send(kind),
                              icon: KoraIcon(sent.isEmpty ? KoraIcons.cam : KoraIcons.plus, size: 18, color: c.ink),
                              label: Text(sent.isEmpty ? 'Send ${documentKindLabel(kind)}' : 'Send a replacement'),
                            ),
                    ),
                  ),
              ],
            ),
          );
        }

        return Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            for (final (i, k) in listed.indexed) ...[if (i > 0) Divider(height: 1, color: c.line), row(k, required: d.required.contains(k))],
            if (extras.isNotEmpty && (!widget.adminReview || extras.any(d.has))) ...[
              const SizedBox(height: 8),
              Text('Also helpful', style: TextStyle(color: c.muted, fontWeight: FontWeight.w600, fontSize: 13)),
              for (final k in extras) ...[Divider(height: 1, color: c.line), row(k, required: false)],
            ],
          ],
        );
      },
    );
  }
}

/// An applicant's documents as the reviewer sees them (read from the admin route given as the key).
final adminDocumentsProvider = FutureProvider.autoDispose.family<ApplicantDocuments, String>(
  (ref, path) async => ApplicantDocuments.fromJson(await ref.read(apiClientProvider).get<Map<String, dynamic>>(path)),
);

/// In an approval card: a "Documents" row with what is missing at a glance, opening the list the reviewer checks against the licences.
class ReviewDocuments extends ConsumerWidget {
  const ReviewDocuments({super.key, required this.ownerKind, required this.ownerId});
  final String ownerKind, ownerId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final docs = ref.watch(adminDocumentsProvider('/admin/applicant-documents?ownerKind=$ownerKind&ownerId=$ownerId')).value;
    final missing = docs?.missing ?? const <String>[];
    return Theme(
      data: Theme.of(context).copyWith(dividerColor: Colors.transparent),
      child: ExpansionTile(
        tilePadding: EdgeInsets.zero,
        childrenPadding: const EdgeInsets.only(bottom: 8),
        title: Row(
          children: [
            const Text('Documents', style: TextStyle(fontWeight: FontWeight.w600)),
            const SizedBox(width: 10),
            if (docs != null)
              StatusPill(
                missing.isEmpty ? '${docs.items.length} sent' : 'Missing: ${missing.map((k) => documentKindLabel(k)).join(', ')}',
                tone: missing.isEmpty ? Tone.good : Tone.warn,
              ),
          ],
        ),
        subtitle: Text('Opening a document is recorded in the audit log.', style: TextStyle(color: c.muted, fontSize: 12)),
        children: [DocumentsPanel(adminOwnerKind: ownerKind, adminOwnerId: ownerId)],
      ),
    );
  }
}
