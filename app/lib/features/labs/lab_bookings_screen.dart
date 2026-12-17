import '../../core/widgets/kora_bar.dart';
import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:intl/intl.dart';
import 'package:share_plus/share_plus.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/payments.dart';
import '../../core/polling.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'lab_providers.dart';

String labWindow(LabBooking b) => '${watDate(b.windowStart)}, ${watTime(b.windowStart)} – ${watTime(b.windowEnd)}';

class LabBookingsScreen extends ConsumerWidget {
  const LabBookingsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final bookings = ref.watch(labBookingsProvider);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Lab bookings'),
      floatingActionButton: FloatingActionButton.extended(
        onPressed: () => context.push('/labs'),
        icon: const Icon(Icons.add_rounded),
        label: const Text('Book tests'),
      ),
      body: bookings.when(
        skipLoadingOnRefresh: true,
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(labBookingsProvider),
        ),
        data: (list) => list.isEmpty
            ? MessageView(
                icon: Icons.biotech_outlined,
                title: 'No lab tests yet',
                body: 'Book tests with a partner lab, at home or at the lab, and get results in the app.',
                actionLabel: 'Browse tests',
                onAction: () => context.push('/labs'),
              )
            : RefreshIndicator(
                onRefresh: () async => ref.invalidate(labBookingsProvider),
                child: Center(
                  child: ConstrainedBox(
                    constraints: const BoxConstraints(maxWidth: 640),
                    child: ListView.separated(
                      padding: const EdgeInsets.fromLTRB(16, 8, 16, 96),
                      itemCount: list.length,
                      separatorBuilder: (_, _) => const SizedBox(height: 10),
                      itemBuilder: (_, i) {
                        final b = list[i];
                        return SurfaceCard(
                          onTap: () => context.push('/lab-bookings/${b.id}'),
                          child: Row(
                            children: [
                              Expanded(
                                child: Column(
                                  crossAxisAlignment: CrossAxisAlignment.start,
                                  children: [
                                    Text(b.tests, style: context.text.titleMedium, maxLines: 2, overflow: TextOverflow.ellipsis),
                                    Text('${b.labName} · ${labWindow(b)}', style: TextStyle(color: c.muted, fontSize: 13)),
                                  ],
                                ),
                              ),
                              const SizedBox(width: 8),
                              StatusPill(humanStatus(b.status), tone: StatusPill.toneFor(b.status)),
                            ],
                          ),
                        );
                      },
                    ),
                  ),
                ),
              ),
      ),
    );
  }
}

class LabBookingDetailScreen extends ConsumerStatefulWidget {
  const LabBookingDetailScreen({super.key, required this.bookingId});
  final String bookingId;

  @override
  ConsumerState<LabBookingDetailScreen> createState() => _LabBookingDetailScreenState();
}

class _LabBookingDetailScreenState extends ConsumerState<LabBookingDetailScreen> {
  static const _final = {'results_ready', 'cancelled', 'expired'};
  final _payKey = ApiClient.newIdempotencyKey();
  Timer? _poll;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _poll = pollStatus(
      status: () => ref.read(labBookingProvider(widget.bookingId)).value?.status,
      moving: (s) => !_final.contains(s),
      refresh: () => ref.invalidate(labBookingProvider(widget.bookingId)),
      every: const Duration(seconds: 20),
    );
  }

  @override
  void dispose() {
    _poll?.cancel();
    super.dispose();
  }

  Future<void> _run(Future<void> Function() action) async {
    setState(() => _busy = true);
    try {
      await action();
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      ref.invalidate(labBookingProvider(widget.bookingId));
      ref.invalidate(labBookingsProvider);
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _cancel(LabBooking b) async {
    final sure = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: const Text('Cancel this booking?'),
        content: Text(
          b.status == 'confirmed'
              ? 'Cancelling well before the collection window gets a full refund; later cancellations are not refunded.'
              : 'Nothing has been charged yet.',
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Keep it')),
          TextButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Cancel booking')),
        ],
      ),
    );
    if (sure != true) return;
    await _run(() async {
      final res = await ref
          .read(apiClientProvider)
          .post<Map<String, dynamic>>('/lab-bookings/${b.id}/cancel', body: {'reason': 'Cancelled by patient'});
      final refund = (res['refundKobo'] as num).toInt();
      if (mounted) {
        showMessage(
          context,
          b.status == 'confirmed'
              ? (refund > 0 ? 'Cancelled. ${naira(refund)} is on its way back to you.' : 'Cancelled. This late cancellation is not refunded.')
              : 'Cancelled',
        );
      }
    });
  }

  Future<void> _open(LabResult r, int index) => _run(() async {
    final bytes = await ref.read(apiClientProvider).bytes('/lab-results/${r.id}/file');
    if (!mounted) return;
    final name =
        'lab-result-${DateFormat('yyyy-MM-dd').format(toWat(r.releasedAt))}-${index + 1}.${r.isImage ? r.contentType.split('/').last.replaceFirst('jpeg', 'jpg') : 'pdf'}';
    if (r.isImage) {
      await showDialog<void>(
        context: context,
        builder: (ctx) => Dialog.fullscreen(
          child: Scaffold(
            appBar: AppBar(
              title: Text('Result ${index + 1}'),
              actions: [
                IconButton(
                  tooltip: 'Save or share',
                  icon: const Icon(Icons.ios_share_rounded),
                  onPressed: () => SharePlus.instance.share(
                    ShareParams(
                      files: [XFile.fromData(bytes, mimeType: r.contentType, name: name)],
                    ),
                  ),
                ),
              ],
            ),
            body: InteractiveViewer(maxScale: 5, child: Center(child: Image.memory(bytes))),
          ),
        ),
      );
    } else {
      // PDFs open in the system viewer via the share sheet (or download on the web).
      await SharePlus.instance.share(
        ShareParams(
          files: [XFile.fromData(bytes, mimeType: r.contentType, name: name)],
          fileNameOverrides: [name],
        ),
      );
    }
  });

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final booking = ref.watch(labBookingProvider(widget.bookingId));
    return Scaffold(
      appBar: const KoraAppBar(title: 'Lab booking'),
      body: booking.when(
        skipLoadingOnRefresh: true,
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(labBookingProvider(widget.bookingId)),
        ),
        data: (b) {
          final step = labSteps.indexOf(b.status);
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
                            Expanded(child: Text(b.labName, style: context.text.titleMedium)),
                            StatusPill(humanStatus(b.status), tone: StatusPill.toneFor(b.status)),
                          ],
                        ),
                        if (b.forLabel != null)
                          Padding(
                            padding: const EdgeInsets.only(top: 4),
                            child: Text('For ${b.forLabel}', style: const TextStyle(fontWeight: FontWeight.w600)),
                          ),
                        const SizedBox(height: 6),
                        Text(b.tests),
                        const SizedBox(height: 10),
                        Text(
                          '${b.mode == 'home' ? 'Home collection' : 'At the lab'} · ${labWindow(b)}',
                          style: TextStyle(color: c.muted, fontSize: 13),
                        ),
                        const SizedBox(height: 10),
                        Row(
                          children: [
                            const Expanded(
                              child: Text('Total', style: TextStyle(fontWeight: FontWeight.w700)),
                            ),
                            Price(b.totalKobo),
                          ],
                        ),
                      ],
                    ),
                  ),
                  if (step >= 0) ...[
                    const SizedBox(height: 12),
                    SurfaceCard(
                      child: Column(
                        children: [
                          for (final (i, s) in labSteps.indexed)
                            Padding(
                              padding: const EdgeInsets.symmetric(vertical: 6),
                              child: Row(
                                children: [
                                  Icon(
                                    i < step
                                        ? Icons.check_circle
                                        : i == step
                                        ? Icons.radio_button_checked
                                        : Icons.radio_button_unchecked,
                                    size: 20,
                                    color: i < step ? c.primary : (i == step ? c.ink : c.line),
                                  ),
                                  const SizedBox(width: 12),
                                  Text(
                                    labStepLabel(s),
                                    style: TextStyle(fontWeight: i == step ? FontWeight.w700 : FontWeight.w500, color: i > step ? c.muted : c.ink),
                                  ),
                                ],
                              ),
                            ),
                        ],
                      ),
                    ),
                  ],
                  if (b.status == 'results_ready') ...[
                    const SizedBox(height: 12),
                    const SectionHeader('Results'),
                    ref
                        .watch(labResultsProvider(b.id))
                        .when(
                          loading: () => const LoadingView(),
                          error: (e, _) => Text(ApiException.from(e).message, style: TextStyle(color: c.danger)),
                          data: (results) => SurfaceCard(
                            padding: EdgeInsets.zero,
                            child: Column(
                              children: [
                                for (final (i, r) in results.indexed)
                                  ListTile(
                                    leading: Icon(r.isImage ? Icons.image_outlined : Icons.picture_as_pdf_outlined),
                                    title: Text('Result ${i + 1}'),
                                    subtitle: Text('Released ${watDateTime(r.releasedAt)}'),
                                    trailing: const Icon(Icons.open_in_new_rounded),
                                    onTap: _busy ? null : () => _open(r, i),
                                  ),
                              ],
                            ),
                          ),
                        ),
                    const SizedBox(height: 8),
                    Text('Discuss your results with a doctor before acting on them.', style: TextStyle(color: c.muted, fontSize: 12)),
                    const SizedBox(height: 8),
                    OutlinedButton.icon(
                      icon: const Icon(Icons.medical_services_outlined),
                      label: const Text('Talk to a doctor'),
                      onPressed: () => context.push('/doctors'),
                    ),
                  ],
                  const SizedBox(height: 16),
                  if (b.status == 'pending_payment') ...[
                    if (b.expiresAt != null)
                      Padding(
                        padding: const EdgeInsets.only(bottom: 10),
                        child: Text('Pay by ${watTime(b.expiresAt!)} to keep this booking.', style: TextStyle(color: c.muted)),
                      ),
                    FilledButton.icon(
                      onPressed: _busy ? null : () => _run(() => startPayment(context, ref, '/lab-bookings/${b.id}/pay', idempotencyKey: _payKey)),
                      icon: const Icon(Icons.lock_outline_rounded),
                      label: Text('Pay ${naira(b.totalKobo)}'),
                    ),
                    const SizedBox(height: 10),
                  ],
                  if (b.status == 'pending_payment' || b.status == 'confirmed')
                    OutlinedButton(onPressed: _busy ? null : () => _cancel(b), child: const Text('Cancel booking')),
                ],
              ),
            ),
          );
        },
      ),
    );
  }
}
