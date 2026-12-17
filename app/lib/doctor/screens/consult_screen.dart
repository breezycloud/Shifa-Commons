import '../../core/widgets/kora_bar.dart';
import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/call/call_screen.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/actions.dart';
import '../../core/widgets/widgets.dart';
import '../doctor_models.dart';
import '../doctor_providers.dart';

/// One consult: who, when, why, and what the doctor can do next in its state.
class ConsultScreen extends ConsumerStatefulWidget {
  const ConsultScreen({super.key, required this.doctorId, required this.consultId});
  final String doctorId, consultId;

  @override
  ConsumerState<ConsultScreen> createState() => _ConsultScreenState();
}

class _ConsultScreenState extends ConsumerState<ConsultScreen> {
  bool _busy = false;
  Timer? _poll;

  @override
  void initState() {
    super.initState();
    _poll = Timer.periodic(const Duration(seconds: 20), (_) => ref.invalidate(doctorConsultsProvider));
  }

  @override
  void dispose() {
    _poll?.cancel();
    super.dispose();
  }

  String get _base => '/partner/consults/${widget.consultId}';

  Future<void> _run(Future<void> Function() action, String done) async {
    setState(() => _busy = true);
    await runAction(context, action, done, after: () => ref.invalidate(doctorConsultsProvider));
    if (mounted) setState(() => _busy = false);
  }

  Future<void> _start() => _run(() => ref.read(apiClientProvider).post<void>('$_base/start'), 'Consult started');

  Future<void> _joinVideo(DoctorConsult x) async {
    setState(() => _busy = true);
    try {
      await joinVideoCall(context, ref, widget.consultId, peerName: x.patientName ?? 'Your patient');
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      ref.invalidate(doctorConsultsProvider);
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _complete(DoctorConsult x) async {
    final notes = await askText(
      context,
      title: 'Complete the consult',
      label: 'Consult notes',
      hint: 'What you found, advised and prescribed. The patient does not see these.',
      minLength: 5,
      maxLength: 10000,
      maxLines: 6,
      confirm: 'Complete',
    );
    if (notes == null || !mounted) return;
    await _run(() => ref.read(apiClientProvider).post<void>('$_base/complete', body: {'notes': notes}), 'Consult completed');
  }

  Future<void> _noShow() async {
    final sure = await confirm(
      context,
      title: 'Patient did not join?',
      body: 'It is marked no-show and the fee is not refunded.',
      yes: 'Mark no-show',
    );
    if (!sure) {
      return;
    }
    if (!mounted) return;
    await _run(() => ref.read(apiClientProvider).post<void>('$_base/no-show'), 'Marked as no-show');
  }

  Future<void> _cancel(DoctorConsult x) async {
    final reason = await askText(
      context,
      title: 'Cancel this consult?',
      label: 'Reason the patient will see',
      hint: 'The patient is refunded in full.',
      minLength: 5,
      maxLength: 500,
      maxLines: 3,
      confirm: 'Cancel consult',
    );
    if (reason == null || !mounted) return;
    await _run(() => ref.read(apiClientProvider).post<void>('$_base/cancel', body: {'reason': reason}), 'Cancelled. The patient is refunded.');
  }

  @override
  Widget build(BuildContext context) {
    final key = (widget.doctorId, widget.consultId);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Consult'),
      body: ref
          .watch(doctorConsultProvider(key))
          .when(
            skipLoadingOnRefresh: true,
            loading: () => const LoadingView(),
            error: (e, _) => MessageView(
              icon: Icons.wifi_off_rounded,
              title: ApiException.from(e).message,
              actionLabel: 'Try again',
              onAction: () => ref.invalidate(doctorConsultsProvider),
            ),
            data: (x) => x == null ? const MessageView(icon: Icons.search_off_rounded, title: 'Consult not found') : _body(context, x),
          ),
    );
  }

  Widget _body(BuildContext context, DoctorConsult x) {
    final c = context.colors;
    final base = '/d/${widget.doctorId}/consults/${x.id}';
    final live = x.status == 'in_progress';
    final buttons = <Widget>[
      if (x.status == 'confirmed') FilledButton(onPressed: _busy ? null : _start, child: const Text('Start consult')),
      if (live && x.mode == 'video')
        FilledButton.icon(onPressed: _busy ? null : () => _joinVideo(x), icon: const Icon(Icons.videocam_rounded), label: const Text('Join video call')),
      if (live) FilledButton(onPressed: _busy ? null : () => _complete(x), child: const Text('Complete consult')),
      if (x.status == 'confirmed' || live || x.status == 'completed')
        OutlinedButton.icon(
          onPressed: () => context.push('$base/chat'),
          icon: const Icon(Icons.chat_bubble_outline_rounded),
          label: const Text('Open chat'),
        ),
      if (live || x.status == 'completed')
        OutlinedButton.icon(
          onPressed: () => context.push('$base/prescribe'),
          icon: const Icon(Icons.medication_outlined),
          label: const Text('Prescribe'),
        ),
      if (x.status == 'confirmed') OutlinedButton(onPressed: _busy ? null : _noShow, child: const Text('Patient did not join')),
      if (x.status == 'confirmed') OutlinedButton(onPressed: _busy ? null : () => _cancel(x), child: const Text('Cancel consult')),
    ];
    return Center(
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 640),
        child: ListView(
          padding: const EdgeInsets.all(16),
          children: [
            SurfaceCard(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(
                    children: [
                      Expanded(child: Text(x.forLabel ?? x.patient, style: context.text.titleLarge)),
                      StatusPill(humanStatus(x.status), tone: StatusPill.toneFor(x.status)),
                    ],
                  ),
                  if (x.forLabel != null) Fact('Booked by', x.patient),
                  const SizedBox(height: 8),
                  Fact('When', '${watDateTime(x.startsAt)} – ${watTime(x.endsAt)}'),
                  Fact('How', switch (x.mode) {
                    'video' => 'Video call',
                    'chat' => 'Chat',
                    _ => 'In person',
                  }),
                  Fact('Reason', x.reason),
                  if (x.notes != null) Fact('Your notes', x.notes),
                ],
              ),
            ),
            const SizedBox(height: 16),
            if (x.status == 'confirmed')
              Padding(
                padding: const EdgeInsets.only(bottom: 12),
                child: Text('You can start from 10 minutes before the booked time.', style: TextStyle(color: c.muted)),
              ),
            for (final b in buttons) Padding(padding: const EdgeInsets.only(bottom: 10), child: b),
          ],
        ),
      ),
    );
  }
}
