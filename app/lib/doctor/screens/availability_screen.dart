import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/actions.dart';
import '../../core/widgets/widgets.dart';
import '../doctor_models.dart';
import '../doctor_providers.dart';

/// The weekly template patients book against, in Abuja time. Saving replaces it; bookings already made are kept.
class AvailabilityScreen extends ConsumerStatefulWidget {
  const AvailabilityScreen({super.key, required this.doctorId});
  final String doctorId;

  @override
  ConsumerState<AvailabilityScreen> createState() => _AvailabilityScreenState();
}

class _AvailabilityScreenState extends ConsumerState<AvailabilityScreen> {
  List<AvailabilityWindow>? _draft;
  String _saved = '';
  bool _busy = false;

  String _signature(List<AvailabilityWindow> w) => w.map((x) => '${x.weekday}|${x.startMinutes}|${x.endMinutes}|${x.slotMinutes}').join(';');

  bool get _dirty => _draft != null && _signature(_draft!) != _saved;

  /// What blocks saving, or null.
  String? get _problem {
    final w = _draft!;
    for (final x in w) {
      final p = x.problem;
      if (p != null) return '${AvailabilityWindow.weekdayNames[x.weekday]}: $p';
    }
    for (var d = 0; d < 7; d++) {
      final day = w.where((x) => x.weekday == d).toList()..sort((a, b) => a.startMinutes.compareTo(b.startMinutes));
      for (var i = 1; i < day.length; i++) {
        if (day[i].startMinutes < day[i - 1].endMinutes) return '${AvailabilityWindow.weekdayNames[d]}: two windows overlap.';
      }
    }
    return null;
  }

  Future<void> _pick(AvailabilityWindow w, {required bool start}) async {
    final t = await showTimePicker(
      context: context,
      initialTime: start ? w.start : w.end,
      helpText: start ? 'From (Abuja time)' : 'Until (Abuja time)',
    );
    if (t == null) return;
    setState(() => start ? w.start = t : w.end = t);
  }

  Future<void> _save() async {
    setState(() => _busy = true);
    final ok = await runAction(
      context,
      () => ref.read(apiClientProvider).put<void>('/partner/doctors/${widget.doctorId}/availability', body: [for (final w in _draft!) w.toJson()]),
      'Hours saved',
    );
    if (ok) {
      _saved = _signature(_draft!);
      ref.invalidate(availabilityProvider(widget.doctorId));
    }
    if (mounted) setState(() => _busy = false);
  }

  void _addWeekdays() => setState(() {
    for (var d = 1; d <= 5; d++) {
      _draft!.add(
        AvailabilityWindow(weekday: d, start: const TimeOfDay(hour: 9, minute: 0), end: const TimeOfDay(hour: 17, minute: 0), slotMinutes: 30),
      );
    }
  });

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final loaded = ref.watch(availabilityProvider(widget.doctorId));
    return loaded.when(
      loading: () => const LoadingView(),
      error: (e, _) => MessageView(
        icon: Icons.wifi_off_rounded,
        title: ApiException.from(e).message,
        actionLabel: 'Try again',
        onAction: () => ref.invalidate(availabilityProvider(widget.doctorId)),
      ),
      data: (server) {
        if (_draft == null) {
          _draft = [for (final w in server) w.copy()];
          _saved = _signature(_draft!);
        }
        final windows = _draft!;
        final order = [...windows]
          ..sort((a, b) => a.weekday != b.weekday ? a.weekday.compareTo(b.weekday) : a.startMinutes.compareTo(b.startMinutes));
        final problem = _problem;
        return Center(
          child: ConstrainedBox(
            constraints: const BoxConstraints(maxWidth: 720),
            child: ListView(
              padding: const EdgeInsets.fromLTRB(16, 8, 16, 32),
              children: [
                Text('Patients can book any free slot inside these windows. Times are Abuja time.', style: TextStyle(color: c.muted)),
                const SizedBox(height: 12),
                if (windows.isEmpty)
                  SurfaceCard(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text('You have no hours set, so nobody can book you.', style: context.text.titleSmall),
                        const SizedBox(height: 8),
                        OutlinedButton(onPressed: _addWeekdays, child: const Text('Start with Monday to Friday, 9 to 5')),
                      ],
                    ),
                  ),
                for (final w in order)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 10),
                    child: SurfaceCard(
                      child: Row(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Expanded(
                            child: Wrap(
                              spacing: 10,
                              runSpacing: 10,
                              crossAxisAlignment: WrapCrossAlignment.center,
                              children: [
                                SizedBox(
                                  width: 150,
                                  child: DropdownButtonFormField<int>(
                                    isExpanded: true,
                                    initialValue: w.weekday,
                                    decoration: const InputDecoration(labelText: 'Day'),
                                    items: [for (var d = 0; d < 7; d++) DropdownMenuItem(value: d, child: Text(AvailabilityWindow.weekdayNames[d]))],
                                    onChanged: (v) => setState(() => w.weekday = v ?? w.weekday),
                                  ),
                                ),
                                OutlinedButton(
                                  style: compactOutlined,
                                  onPressed: () => _pick(w, start: true),
                                  child: Text('From ${w.start.format(context)}'),
                                ),
                                OutlinedButton(
                                  style: compactOutlined,
                                  onPressed: () => _pick(w, start: false),
                                  child: Text('Until ${w.end.format(context)}'),
                                ),
                                SizedBox(
                                  width: 130,
                                  child: DropdownButtonFormField<int>(
                                    isExpanded: true,
                                    initialValue: w.slotMinutes,
                                    decoration: const InputDecoration(labelText: 'Slot'),
                                    items: [for (final m in AvailabilityWindow.slotChoices) DropdownMenuItem(value: m, child: Text('$m min'))],
                                    onChanged: (v) => setState(() => w.slotMinutes = v ?? w.slotMinutes),
                                  ),
                                ),
                              ],
                            ),
                          ),
                          IconButton(
                            tooltip: 'Remove',
                            onPressed: () => setState(() => windows.remove(w)),
                            icon: const Icon(Icons.delete_outline_rounded),
                          ),
                        ],
                      ),
                    ),
                  ),
                TextButton.icon(
                  onPressed: () => setState(
                    () => windows.add(
                      AvailabilityWindow(
                        weekday: 1,
                        start: const TimeOfDay(hour: 9, minute: 0),
                        end: const TimeOfDay(hour: 12, minute: 0),
                        slotMinutes: 30,
                      ),
                    ),
                  ),
                  icon: const Icon(Icons.add_rounded),
                  label: const Text('Add a window'),
                ),
                if (problem != null)
                  Padding(
                    padding: const EdgeInsets.only(top: 8),
                    child: Text(problem, style: TextStyle(color: c.danger)),
                  ),
                const SizedBox(height: 16),
                FilledButton(onPressed: _busy || !_dirty || problem != null ? null : _save, child: Text(_busy ? 'Saving…' : 'Save hours')),
              ],
            ),
          ),
        );
      },
    );
  }
}
