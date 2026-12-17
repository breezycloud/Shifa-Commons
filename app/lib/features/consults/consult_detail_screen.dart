import '../../core/widgets/kora_bar.dart';
import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/call/call_screen.dart';
import '../../core/format.dart';
import '../../core/payments.dart';
import '../../core/polling.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'consult_providers.dart';

class ConsultDetailScreen extends ConsumerStatefulWidget {
  const ConsultDetailScreen({super.key, required this.consultId});
  final String consultId;

  @override
  ConsumerState<ConsultDetailScreen> createState() => _ConsultDetailScreenState();
}

class _ConsultDetailScreenState extends ConsumerState<ConsultDetailScreen> {
  final _payKey = ApiClient.newIdempotencyKey();
  Timer? _tick;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    // Picks up the payment confirmation and the doctor starting or completing the consult; also
    // re-evaluates "opens at" times on screen.
    _tick = pollStatus(
      status: () => ref.read(consultProvider(widget.consultId)).value?.status,
      moving: (s) => s == 'confirmed' || s == 'in_progress',
      refresh: () => ref.invalidate(consultProvider(widget.consultId)),
      every: const Duration(seconds: 15),
      onTick: () {
        if (mounted) setState(() {});
      },
    );
  }

  @override
  void dispose() {
    _tick?.cancel();
    super.dispose();
  }

  Future<void> _run(Future<void> Function() action) async {
    setState(() => _busy = true);
    try {
      await action();
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      ref.invalidate(consultProvider(widget.consultId));
      ref.invalidate(consultsProvider);
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _joinVideo(Consult x) => _run(() => joinVideoCall(context, ref, widget.consultId, peerName: x.doctorName));

  Future<void> _cancel(Consult x) async {
    // Tell them what they would get back before they decide, not after.
    int? refundNow;
    if (x.status == 'confirmed') {
      try {
        refundNow = ((await ref.read(apiClientProvider).get<Map<String, dynamic>>('/consults/${x.id}/cancel-preview'))['refundKobo'] as num).toInt();
      } on ApiException {
        refundNow = null; // fall back to the general wording; cancelling still works
      }
    }
    if (!mounted) return;
    final sure = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: const Text('Cancel this consultation?'),
        content: Text(
          x.status != 'confirmed'
              ? 'The time will be released for other patients.'
              : refundNow == null
                  ? 'Your refund depends on how close to the start you cancel.'
                  : refundNow > 0
                      ? 'If you cancel now, ${naira(refundNow)} is refunded to you.'
                      : 'This is too close to the start for a refund. If you cancel now, nothing is refunded.',
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Keep it')),
          TextButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Cancel consultation')),
        ],
      ),
    );
    if (sure != true) return;
    await _run(() async {
      final res = await ref.read(apiClientProvider).post<Map<String, dynamic>>('/consults/${x.id}/cancel', body: {'reason': 'Cancelled by patient'});
      final refund = (res['refundKobo'] as num).toInt();
      if (mounted) {
        showMessage(
          context,
          x.status == 'confirmed'
              ? (refund > 0 ? 'Cancelled. ${naira(refund)} is on its way back to you.' : 'Cancelled. This late cancellation is not refunded.')
              : 'Cancelled',
        );
      }
    });
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final consult = ref.watch(consultProvider(widget.consultId));
    return Scaffold(
      appBar: const KoraAppBar(title: 'Consultation'),
      body: consult.when(
        skipLoadingOnRefresh: true,
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(consultProvider(widget.consultId)),
        ),
        data: (x) {
          final now = DateTime.now();
          final live = x.status == 'confirmed' || x.status == 'in_progress';
          final open = live && !now.isBefore(x.joinOpensAt);
          return Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 640),
              child: ListView(
                padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
                children: [
                  SurfaceCard(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Row(
                          children: [
                            Expanded(child: Text(x.doctorName, style: context.text.titleMedium)),
                            StatusPill(humanStatus(x.status), tone: StatusPill.toneFor(x.status)),
                          ],
                        ),
                        if (x.forLabel != null)
                          Padding(
                            padding: const EdgeInsets.only(top: 4),
                            child: Text('For ${x.forLabel}', style: const TextStyle(fontWeight: FontWeight.w600)),
                          ),
                        Text(x.specialty, style: TextStyle(color: c.muted)),
                        const SizedBox(height: 14),
                        _Fact(Icons.event_outlined, '${watDateTime(x.startsAt)} – ${watTime(x.endsAt)}'),
                        _Fact(switch (x.mode) {
                          'video' => Icons.videocam_outlined,
                          'chat' => Icons.chat_bubble_outline_rounded,
                          _ => Icons.local_hospital_outlined,
                        }, consultModeLabel(x.mode)),
                        _Fact(Icons.payments_outlined, naira(x.feeKobo)),
                        if (x.reason != null) _Fact(Icons.notes_rounded, x.reason!),
                      ],
                    ),
                  ),
                  const SizedBox(height: 16),
                  if (x.status == 'pending_payment') ...[
                    if (x.expiresAt != null)
                      Padding(
                        padding: const EdgeInsets.only(bottom: 10),
                        child: Text('Pay by ${watTime(x.expiresAt!)} to keep this time.', style: TextStyle(color: c.muted)),
                      ),
                    FilledButton.icon(
                      onPressed: _busy ? null : () => _run(() => startPayment(context, ref, '/consults/${x.id}/pay', idempotencyKey: _payKey)),
                      icon: const Icon(Icons.lock_outline_rounded),
                      label: Text('Pay ${naira(x.feeKobo)}'),
                    ),
                  ],
                  if (live) ...[
                    if (!open)
                      SurfaceCard(
                        child: Row(
                          children: [
                            Icon(Icons.schedule_rounded, color: c.muted),
                            const SizedBox(width: 12),
                            Expanded(
                              child: Text(
                                x.mode == 'in_person'
                                    ? 'Arrive a few minutes early. You can message the doctor from ${watTime(x.joinOpensAt)}.'
                                    : '${x.mode == 'video' ? 'The video room and chat open' : 'Chat opens'} at ${watTime(x.joinOpensAt)}.',
                              ),
                            ),
                          ],
                        ),
                      ),
                    if (open && x.mode == 'video') ...[
                      FilledButton.icon(
                        onPressed: _busy ? null : () => _joinVideo(x),
                        icon: const Icon(Icons.videocam_rounded),
                        label: const Text('Join video call'),
                      ),
                      const SizedBox(height: 10),
                    ],
                    if (open && x.mode == 'chat')
                      FilledButton.icon(
                        onPressed: () => context.push('/consults/${x.id}/chat'),
                        icon: const Icon(Icons.chat_bubble_outline_rounded),
                        label: const Text('Open chat'),
                      )
                    else if (open)
                      OutlinedButton.icon(
                        onPressed: () => context.push('/consults/${x.id}/chat'),
                        icon: const Icon(Icons.chat_bubble_outline_rounded),
                        label: const Text('Message the doctor'),
                      ),
                  ],
                  if (x.status == 'completed') ...[
                    if (x.notes != null && x.notes!.isNotEmpty)
                      SurfaceCard(
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [const SectionHeader("Doctor's notes"), Text(x.notes!)],
                        ),
                      ),
                    const SizedBox(height: 12),
                    OutlinedButton.icon(
                      icon: const Icon(Icons.receipt_long_outlined),
                      label: const Text('Prescriptions from your doctor'),
                      onPressed: () => context.push('/prescriptions'),
                    ),
                    const SizedBox(height: 10),
                    OutlinedButton.icon(
                      icon: const Icon(Icons.forum_outlined),
                      label: const Text('Read the chat'),
                      onPressed: () => context.push('/consults/${x.id}/chat'),
                    ),
                  ],
                  if (x.status == 'pending_payment' || x.status == 'confirmed') ...[
                    const SizedBox(height: 10),
                    OutlinedButton(onPressed: _busy ? null : () => _cancel(x), child: const Text('Cancel consultation')),
                  ],
                ],
              ),
            ),
          );
        },
      ),
    );
  }
}

class _Fact extends StatelessWidget {
  const _Fact(this.icon, this.text);
  final IconData icon;
  final String text;

  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.symmetric(vertical: 4),
    child: Row(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Icon(icon, size: 20, color: context.colors.muted),
        const SizedBox(width: 10),
        Expanded(child: Text(text)),
      ],
    ),
  );
}
