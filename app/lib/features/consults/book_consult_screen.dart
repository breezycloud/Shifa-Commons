import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:intl/intl.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/payments.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'consult_providers.dart';
import 'doctors_screen.dart';
import '../profile/who_for.dart';

class BookConsultScreen extends ConsumerStatefulWidget {
  const BookConsultScreen({super.key, required this.doctor});
  final Doctor doctor;

  @override
  ConsumerState<BookConsultScreen> createState() => _BookConsultScreenState();
}

class _BookConsultScreenState extends ConsumerState<BookConsultScreen> {
  static const _days = 14;

  final _payKey = ApiClient.newIdempotencyKey();
  final _reason = TextEditingController();
  late DateTime _day = watToday();
  Slot? _slot;
  late String _mode = widget.doctor.modes.first;
  String? _forId;
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _reason.dispose();
    super.dispose();
  }

  Future<void> _book() async {
    final slot = _slot;
    if (slot == null) return setState(() => _error = 'Choose a time.');
    setState(() {
      _busy = true;
      _error = null;
    });
    String? consultId;
    try {
      final api = ref.read(apiClientProvider);
      final created = await api.post<Map<String, dynamic>>(
        '/consults',
        body: {
          'doctorId': widget.doctor.id,
          'startsAt': slot.startsAt.toUtc().toIso8601String(),
          'mode': _mode,
          'reason': _reason.text.trim().isEmpty ? null : _reason.text.trim(),
          if (_forId != null) 'dependantId': _forId,
        },
      );
      consultId = created['id'] as String;
      ref.invalidate(consultsProvider);
      if (!mounted) return;
      await startPayment(context, ref, '/consults/$consultId/pay', idempotencyKey: _payKey);
      if (mounted) context.pushReplacement('/consults/$consultId');
    } on ApiException catch (e) {
      if (consultId != null && mounted) {
        // The slot is held; payment can be retried from the consult screen.
        showMessage(context, e.message);
        context.pushReplacement('/consults/$consultId');
        return;
      }
      ref.invalidate(slotsProvider((widget.doctor.id, _day)));
      setState(() {
        _error = e.message;
        _slot = null;
      });
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final d = widget.doctor;
    final today = watToday();
    final slots = ref.watch(slotsProvider((d.id, _day)));
    final gap = const SizedBox(height: 20);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Book a consultation'),
      body: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 600),
          child: ListView(
            padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
            children: [
              DoctorCard(doctor: d),
              gap,
              const SectionHeader('Day'),
              SizedBox(
                height: 72,
                child: ListView.separated(
                  scrollDirection: Axis.horizontal,
                  itemCount: _days,
                  separatorBuilder: (_, _) => const SizedBox(width: 8),
                  itemBuilder: (_, i) {
                    final day = today.add(Duration(days: i));
                    final on = day == _day;
                    return Material(
                      color: on ? c.ink : c.surface,
                      borderRadius: BorderRadius.circular(18),
                      child: InkWell(
                        borderRadius: BorderRadius.circular(18),
                        onTap: () => setState(() {
                          _day = day;
                          _slot = null;
                        }),
                        child: SizedBox(
                          width: 58,
                          child: Column(
                            mainAxisAlignment: MainAxisAlignment.center,
                            children: [
                              Text(i == 0 ? 'Today' : DateFormat('EEE').format(day), style: TextStyle(color: on ? c.onInk : c.muted, fontSize: 12)),
                              Text(
                                '${day.day}',
                                style: TextStyle(color: on ? c.onInk : c.ink, fontSize: 20, fontWeight: FontWeight.w700),
                              ),
                            ],
                          ),
                        ),
                      ),
                    );
                  },
                ),
              ),
              gap,
              const SectionHeader('Time (Abuja)'),
              slots.when(
                loading: () => const LoadingView(),
                error: (e, _) => Text(ApiException.from(e).message, style: TextStyle(color: c.danger)),
                data: (list) => list.isEmpty
                    ? Text('No free times on this day. Try another day.', style: TextStyle(color: c.muted))
                    : Wrap(
                        spacing: 8,
                        runSpacing: 8,
                        children: [
                          for (final s in list)
                            ChoiceChip(
                              label: Text(watTime(s.startsAt)),
                              selected: _slot?.startsAt == s.startsAt,
                              onSelected: (_) => setState(() => _slot = s),
                            ),
                        ],
                      ),
              ),
              gap,
              const SectionHeader('How'),
              SegmentedButton<String>(
                segments: [
                  for (final m in d.modes)
                    ButtonSegment(
                      value: m,
                      label: Text(consultModeLabel(m)),
                      icon: Icon(switch (m) {
                        'video' => Icons.videocam_outlined,
                        'chat' => Icons.chat_bubble_outline_rounded,
                        _ => Icons.local_hospital_outlined,
                      }),
                    ),
                ],
                selected: {_mode},
                onSelectionChanged: (s) => setState(() => _mode = s.first),
              ),
              gap,
              WhoIsItFor(value: _forId, onChanged: (v) => setState(() => _forId = v), hint: 'The doctor sees who the consult is for.'),
              const SectionHeader('What would you like help with?'),
              TextField(
                controller: _reason,
                maxLines: 3,
                maxLength: 1000,
                decoration: const InputDecoration(hintText: 'e.g. Headaches for a week, worse in the morning'),
              ),
              if (_error != null)
                Padding(
                  padding: const EdgeInsets.only(top: 4),
                  child: Text(_error!, style: TextStyle(color: c.danger)),
                ),
              const SizedBox(height: 12),
              FilledButton.icon(
                onPressed: _busy ? null : _book,
                icon: const Icon(Icons.lock_outline_rounded),
                label: Text(
                  _busy
                      ? 'Booking…'
                      : _slot == null
                      ? 'Book for ${naira(d.feeKobo)}'
                      : 'Book ${watTime(_slot!.startsAt)} · ${naira(d.feeKobo)}',
                ),
              ),
              const SizedBox(height: 10),
              Text(
                'Your time is held while you pay. Emergencies: call 112 instead of booking.',
                style: TextStyle(color: c.muted, fontSize: 12),
                textAlign: TextAlign.center,
              ),
            ],
          ),
        ),
      ),
    );
  }
}
