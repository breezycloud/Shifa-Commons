import 'dart:async';
import 'dart:convert';

import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:intl/intl.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/actions.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/widgets.dart';
import '../../partner/partner_models.dart';
import '../lab_models.dart';
import '../lab_providers.dart';

/// The day's paid bookings, in the order work happens: collect the sample, process it, upload the result.
/// Re-read every 30 s so new bookings appear without a refresh.
class BookingsScreen extends ConsumerStatefulWidget {
  const BookingsScreen({super.key, required this.labId});
  final String labId;

  @override
  ConsumerState<BookingsScreen> createState() => _BookingsScreenState();
}

class _BookingsScreenState extends ConsumerState<BookingsScreen> {
  late DateTime _day = watToday();
  final _busy = <String>{};
  Timer? _poll;

  @override
  void initState() {
    super.initState();
    _poll = Timer.periodic(const Duration(seconds: 30), (_) => ref.invalidate(labBookingsProvider));
  }

  @override
  void dispose() {
    _poll?.cancel();
    super.dispose();
  }

  void _move(int days) => setState(() => _day = _day.add(Duration(days: days)));

  String get _base => '/partner/lab-bookings';

  Future<void> _act(LabQueueItem b, Future<void> Function(ApiClient api) action, String done) async {
    setState(() => _busy.add(b.id));
    await runAction(context, () => action(ref.read(apiClientProvider)), done, after: () => ref.invalidate(labBookingsProvider));
    if (mounted) setState(() => _busy.remove(b.id));
  }

  Future<void> _assign(LabQueueItem b) async {
    final staff = await ref.read(labStaffProvider(widget.labId).future);
    if (!mounted) return;
    final picked = await showDialog<StaffMember>(
      context: context,
      builder: (ctx) => SimpleDialog(
        title: const Text('Who collects the sample?'),
        children: [
          for (final m in staff)
            SimpleDialogOption(onPressed: () => Navigator.pop(ctx, m), child: Text(m.fullName ?? m.phone ?? 'Not signed in yet')),
        ],
      ),
    );
    if (picked == null || !mounted) return;
    await _act(b, (api) => api.post<void>('$_base/${b.id}/assign', body: {'userId': picked.userId}), 'Assigned');
  }

  Future<void> _uploadResult(LabQueueItem b) async {
    final file = await ref.read(resultPickerProvider)();
    if (file == null || !mounted) return;
    await _act(
      b,
      (api) => api.upload<Object?>('$_base/${b.id}/results', FormData.fromMap({'file': MultipartFile.fromBytes(file.bytes, filename: file.name)})),
      b.status == 'results_ready' ? 'Added. The patient can see it with the rest.' : 'Uploaded. The patient is notified.',
    );
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final list = ref.watch(labBookingsProvider((widget.labId, _day)));
    final staff = ref.watch(labStaffProvider(widget.labId)).value ?? const <StaffMember>[];
    final isToday = _day == watToday();
    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
          child: Container(
            padding: const EdgeInsets.all(4),
            decoration: BoxDecoration(color: c.surface, borderRadius: BorderRadius.circular(999)),
            child: Row(
              children: [
                RoundIconButton(svg: '<path d="M15 5l-7 7 7 7"/>', tooltip: 'Previous day', size: 48, onPressed: () => _move(-1)),
                Expanded(
                  child: Text(
                    isToday ? 'Today · ${DateFormat('EEE d MMM').format(_day)}' : DateFormat('EEEE d MMM').format(_day),
                    textAlign: TextAlign.center,
                    style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w600),
                  ),
                ),
                if (!isToday) TextButton(onPressed: () => setState(() => _day = watToday()), child: const Text('Today')),
                RoundIconButton(svg: KoraIcons.chevron, tooltip: 'Next day', size: 48, filled: true, onPressed: () => _move(1)),
              ],
            ),
          ),
        ),
        Expanded(
          child: list.when(
            skipLoadingOnRefresh: true,
            loading: () => const LoadingView(),
            error: (e, _) => MessageView(
              icon: Icons.wifi_off_rounded,
              title: ApiException.from(e).message,
              actionLabel: 'Try again',
              onAction: () => ref.invalidate(labBookingsProvider),
            ),
            data: (items) => items.isEmpty
                ? MessageView(
                    icon: Icons.event_available_outlined,
                    title: isToday ? 'No bookings today' : 'No bookings this day',
                    body: 'Paid bookings appear here.',
                  )
                : RefreshIndicator(
                    onRefresh: () async => ref.invalidate(labBookingsProvider),
                    child: ListView.separated(
                      padding: const EdgeInsets.fromLTRB(16, 4, 16, 24),
                      itemCount: items.length,
                      separatorBuilder: (_, _) => const SizedBox(height: 10),
                      itemBuilder: (_, i) {
                        final b = items[i];
                        final collector = staff.where((m) => m.userId == b.phlebotomistUserId).firstOrNull;
                        return _BookingCard(
                          booking: b,
                          collectorName: collector == null ? null : (collector.fullName ?? collector.phone),
                          busy: _busy.contains(b.id),
                          muted: c.muted,
                          onAssign: () => _assign(b),
                          onCollected: () => _act(b, (api) => api.post<void>('$_base/${b.id}/collected'), 'Marked as collected'),
                          onProcessing: () => _act(b, (api) => api.post<void>('$_base/${b.id}/processing'), 'Marked as processing'),
                          onUpload: () => _uploadResult(b),
                        );
                      },
                    ),
                  ),
          ),
        ),
      ],
    );
  }
}

class _BookingCard extends StatelessWidget {
  const _BookingCard({
    required this.booking,
    required this.collectorName,
    required this.busy,
    required this.muted,
    required this.onAssign,
    required this.onCollected,
    required this.onProcessing,
    required this.onUpload,
  });
  final LabQueueItem booking;
  final String? collectorName;
  final bool busy;
  final Color muted;
  final VoidCallback onAssign, onCollected, onProcessing, onUpload;

  /// The address is stored as JSON ({"line1": …, "landmark": …}); show it as one line.
  static String? _address(String? raw) {
    if (raw == null || raw.isEmpty) return null;
    try {
      final j = jsonDecode(raw);
      if (j is Map) return [j['line1'], j['landmark']].whereType<String>().where((s) => s.isNotEmpty).join(', ');
    } on FormatException {
      // Not JSON: show as is.
    }
    return raw;
  }

  @override
  Widget build(BuildContext context) {
    final b = booking;
    final address = b.isHome ? _address(b.address) : null;
    final actions = <Widget>[
      if (b.status == 'confirmed' && b.isHome && b.phlebotomistUserId == null)
        OutlinedButton(style: compactOutlined, onPressed: busy ? null : onAssign, child: const Text('Assign collector')),
      if (b.status == 'confirmed') FilledButton(style: compactButton, onPressed: busy ? null : onCollected, child: const Text('Sample collected')),
      if (b.status == 'sample_collected')
        FilledButton(style: compactButton, onPressed: busy ? null : onProcessing, child: const Text('Start processing')),
      if (b.status == 'processing' || b.status == 'results_ready')
        FilledButton.icon(
          style: compactButton,
          onPressed: busy ? null : onUpload,
          icon: const Icon(Icons.upload_file_rounded),
          label: Text(b.status == 'results_ready' ? 'Add another file' : 'Upload result'),
        ),
    ];
    return SurfaceCard(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Expanded(child: Text('${watTime(b.windowStart)} – ${watTime(b.windowEnd)}', style: context.text.titleMedium)),
              StatusPill(b.isHome ? 'Home' : 'At lab', tone: b.isHome ? Tone.info : Tone.neutral),
              const SizedBox(width: 6),
              StatusPill(humanStatus(b.status), tone: StatusPill.toneFor(b.status)),
            ],
          ),
          const SizedBox(height: 6),
          if (b.forLabel != null) Text('For ${b.forLabel}', key: const Key('for-label'), style: context.text.titleSmall),
          Text(
            [if (b.forLabel != null) 'Booked by ${b.patient}' else b.patient, if (b.patientPhone != null) b.patientPhone!].join(' · '),
            style: b.forLabel != null ? TextStyle(color: muted) : context.text.titleSmall,
          ),
          const SizedBox(height: 4),
          Text(b.tests, style: TextStyle(color: muted)),
          if (address != null && address.isNotEmpty)
            Padding(
              padding: const EdgeInsets.only(top: 4),
              child: Row(
                children: [
                  Icon(Icons.home_outlined, size: 16, color: muted),
                  const SizedBox(width: 4),
                  Expanded(
                    child: Text(address, style: TextStyle(color: muted)),
                  ),
                ],
              ),
            ),
          if (collectorName != null)
            Padding(
              padding: const EdgeInsets.only(top: 4),
              child: Text('Collector: $collectorName', style: TextStyle(color: muted)),
            ),
          if (actions.isNotEmpty) ...[const SizedBox(height: 12), Wrap(spacing: 8, runSpacing: 8, children: actions)],
        ],
      ),
    );
  }
}
