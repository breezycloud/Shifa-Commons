import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../api/api_client.dart';
import '../api/api_error.dart';
import '../widgets/kora_bar.dart';
import '../widgets/kora_icons.dart';

import '../theme/tokens.dart';
import '../widgets/widgets.dart';
import 'documents.dart';
import 'onboarding_widgets.dart';

/// The application that was just sent, so the landing page can open it for the next step (sending documents).
class JustApplied extends Notifier<String?> {
  @override
  String? build() => null;
  void set(String? id) => state = id;
}

final justAppliedProvider = NotifierProvider<JustApplied, String?>(JustApplied.new);

/// The id in a create-application response: a bare id, or an object with an `id`.
String? applicationIdOf(Object? response) => response is String ? response : (response is Map ? response['id'] as String? : null);

enum ApplicantKind { pharmacy, lab, doctor }

extension on ApplicantKind {
  String get noun => switch (this) { ApplicantKind.pharmacy => 'pharmacy', ApplicantKind.lab => 'laboratory', ApplicantKind.doctor => 'doctor profile' };
  String get basePathPrefix => switch (this) { ApplicantKind.pharmacy => '/partner/pharmacies', ApplicantKind.lab => '/partner/labs', ApplicantKind.doctor => '/partner/doctors' };
  String get checks => switch (this) {
    ApplicantKind.pharmacy => 'the CAC registration, the PCN premises licence and the superintendent pharmacist',
    ApplicantKind.lab => 'the MLSCN licence and the lead scientist',
    ApplicantKind.doctor => 'your MDCN registration',
  };
}

String documentsBasePath(ApplicantKind kind, String id) => '${kind.basePathPrefix}/$id';

/// Opens the just-sent application once, when the landing page has loaded it.
void openJustApplied(BuildContext context, WidgetRef ref, ApplicantKind kind, Iterable<({String id, String name, String status})> applications,
    {Widget Function(String id)? editBuilder, VoidCallback? onChanged}) {
  final target = ref.read(justAppliedProvider);
  if (target == null) return;
  final match = applications.where((a) => a.id == target).firstOrNull;
  if (match == null) return;
  WidgetsBinding.instance.addPostFrameCallback((_) {
    if (!context.mounted) return;
    ref.read(justAppliedProvider.notifier).set(null);
    openApplication(context, kind: kind, id: match.id, name: match.name, status: match.status, editBuilder: editBuilder, onChanged: onChanged);
  });
}

/// Opens the application screen on top of the current page. [editBuilder] opens the app's own form to correct the details;
/// [onChanged] is called after the application is sent back for review, so the page underneath refreshes.
Future<void> openApplication(
  BuildContext context, {
  required ApplicantKind kind,
  required String id,
  required String name,
  required String status,
  Widget Function(String id)? editBuilder,
  VoidCallback? onChanged,
}) => Navigator.of(context).push(
  MaterialPageRoute<void>(builder: (_) => ApplicationScreen(kind: kind, id: id, name: name, status: status, editBuilder: editBuilder, onChanged: onChanged)),
);

/// Where an applicant (pharmacy, lab or doctor) sees how far their application has got, sends their documents, fixes what a reviewer
/// asked for, and learns what comes next.
class ApplicationScreen extends ConsumerStatefulWidget {
  const ApplicationScreen({super.key, required this.kind, required this.id, required this.name, required this.status, this.editBuilder, this.onChanged});
  final ApplicantKind kind;
  final String id, name, status;
  final Widget Function(String id)? editBuilder;
  final VoidCallback? onChanged;

  @override
  ConsumerState<ApplicationScreen> createState() => _ApplicationScreenState();
}

class _ApplicationScreenState extends ConsumerState<ApplicationScreen> {
  bool _sending = false;

  Future<void> _resubmit() async {
    setState(() => _sending = true);
    try {
      await ref.read(apiClientProvider).post<void>('${documentsBasePath(widget.kind, widget.id)}/resubmit');
      widget.onChanged?.call();
      if (!mounted) return;
      showMessage(context, 'Sent back for review. We will message you with the decision.');
      Navigator.of(context).pop();
    } on ApiException catch (e) {
      if (mounted) {
        showMessage(context, e.message);
        setState(() => _sending = false);
      }
    }
  }

  Future<void> _edit() async {
    await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => widget.editBuilder!(widget.id)));
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final kind = widget.kind;
    final base = documentsBasePath(kind, widget.id);
    final docs = ref.watch(applicantDocumentsProvider(base)).value;
    final review = docs?.review;
    final complete = docs?.complete ?? false;
    final approved = widget.status == 'active';
    final suspended = widget.status == 'suspended';
    final rejected = widget.status == 'rejected' || (review?.rejected ?? false);
    final sentBack = widget.status == 'needs_changes' && !rejected;
    final step = approved ? 3 : (complete && !sentBack ? 2 : 1);

    final (headline, body, tone) = approved
        ? ('You are approved', 'Your ${kind.noun} is live. Sign out and back in once so the app picks up your new access, then follow the "Get started" list.', Tone.good)
        : suspended
        ? ('Your ${kind.noun} is suspended', 'Contact operations to find out why and what is needed to restore it.', Tone.bad)
        : rejected
        ? ('Not approved', review?.reason ?? 'The review team could not approve this application.', Tone.bad)
        : sentBack
        ? ('Changes requested', review?.reason ?? 'The review team asked for a change.', Tone.warn)
        : complete
        ? ('With our reviewers', 'We check ${kind.checks} with the issuing body, then message you the result. You can still add or replace documents while you wait.', Tone.info)
        : ('Send your documents', 'Reviewers cannot start until the documents marked "Needed" are here. Photos or PDFs, up to 10 MB each.', Tone.warn);

    return OnboardPage(
      title: 'Your application',
      children: [
        OnboardCard(
          title: widget.name,
          subtitle: 'Application to list as a ${kind.noun}',
          child: Padding(
            padding: const EdgeInsets.only(top: 6, bottom: 4),
            child: StepsHeader(labels: const ['Details', 'Documents', 'Review'], current: step),
          ),
        ),
        const SizedBox(height: 12),
        Container(
          width: double.infinity,
          padding: const EdgeInsets.all(18),
          decoration: BoxDecoration(
            color: switch (tone) { Tone.good => c.success.withValues(alpha: 0.14), Tone.bad => c.dangerSoft, Tone.warn => c.warning.withValues(alpha: 0.16), _ => c.primarySoft },
            borderRadius: BorderRadius.circular(28),
          ),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(headline, style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w600)),
              const SizedBox(height: 4),
              Text(body, style: TextStyle(color: c.ink.withValues(alpha: 0.85), height: 1.4)),
              if (sentBack && (review?.documentKinds.isNotEmpty ?? false)) ...[
                const SizedBox(height: 10),
                Text('Please send again: ${review!.documentKinds.map(documentKindLabel).join(', ')}.', style: const TextStyle(fontWeight: FontWeight.w600, height: 1.4)),
              ],
              if (rejected) ...[
                const SizedBox(height: 10),
                Text('If you think this is a mistake, contact support and quote the name above.', style: TextStyle(color: c.ink.withValues(alpha: 0.7), fontSize: 13, height: 1.4)),
              ],
            ],
          ),
        ),
        if (sentBack) ...[
          const SizedBox(height: 12),
          if (widget.editBuilder != null)
            OutlinedButton.icon(
              key: const Key('application-edit'),
              onPressed: _edit,
              icon: KoraIcon(KoraIcons.doc, size: 18, color: c.ink),
              label: const Text('Edit your details'),
            ),
        ],
        if (!rejected) ...[
          const SizedBox(height: 12),
          OnboardCard(title: 'Documents', subtitle: 'Kept private and encrypted. Only the review team can open them.', child: DocumentsPanel(basePath: base)),
        ],
        if (sentBack) ...[
          const SizedBox(height: 16),
          PillCta(key: const Key('application-resubmit'), label: 'Send for review again', loading: _sending, onPressed: _sending ? null : _resubmit),
          const SizedBox(height: 4),
          Padding(
            padding: const EdgeInsets.symmetric(vertical: 8),
            child: Text('Do this once you have fixed what was asked. The review team is told straight away.', textAlign: TextAlign.center, style: TextStyle(color: c.muted, fontSize: 13)),
          ),
        ],
        if (!rejected && !sentBack) ...[
          const SizedBox(height: 12),
          OnboardCard(
            title: 'What happens next',
            child: Column(
              children: [
                for (final (i, t) in [
                  'You send the documents above.',
                  'A reviewer checks ${kind.checks}.',
                  'You get a text message with the decision. If something needs fixing, it says what.',
                  if (kind != ApplicantKind.doctor) 'Sign in again, add your team and your first ${kind == ApplicantKind.lab ? 'tests' : 'stock'}, and you are live.' else 'Sign in again, set your hours, and patients can book you.',
                ].indexed)
                  Padding(
                    padding: const EdgeInsets.symmetric(vertical: 6),
                    child: Row(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Container(
                          width: 24,
                          height: 24,
                          decoration: BoxDecoration(color: c.canvas, shape: BoxShape.circle),
                          child: Center(child: Text('${i + 1}', style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 12))),
                        ),
                        const SizedBox(width: 12),
                        Expanded(child: Text(t, style: const TextStyle(height: 1.35))),
                      ],
                    ),
                  ),
              ],
            ),
          ),
        ],
      ],
    );
  }
}

/// A standalone documents page, e.g. a rider sending their ID and driving licence.
class DocumentsScreen extends StatelessWidget {
  const DocumentsScreen({super.key, required this.basePath, required this.title, required this.intro});
  final String basePath, title, intro;

  @override
  Widget build(BuildContext context) => OnboardPage(
    title: title,
    children: [
      OnboardCard(title: 'Your documents', subtitle: intro, child: DocumentsPanel(basePath: basePath)),
    ],
  );
}

/// A small status chip row for gate screens: documents sent so far against what is needed.
class DocumentsProgress extends ConsumerWidget {
  const DocumentsProgress({super.key, required this.basePath});
  final String basePath;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final docs = ref.watch(applicantDocumentsProvider(basePath)).value;
    if (docs == null) return const SizedBox.shrink();
    final sent = docs.required.length - docs.missing.length;
    return StatusPill(docs.complete ? 'Documents sent' : 'Documents $sent of ${docs.required.length}', tone: docs.complete ? Tone.good : Tone.warn);
  }
}
