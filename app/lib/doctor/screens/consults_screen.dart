import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:intl/intl.dart';

import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/kora_bar.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/widgets.dart';
import '../doctor_models.dart';
import '../doctor_providers.dart';

enum _Range { today, next, past }

/// Booked consults: today, the next two weeks, or the last two weeks. Today re-reads every 30 s.
class ConsultsScreen extends ConsumerStatefulWidget {
  const ConsultsScreen({super.key, required this.doctorId});
  final String doctorId;

  @override
  ConsumerState<ConsultsScreen> createState() => _ConsultsScreenState();
}

class _ConsultsScreenState extends ConsumerState<ConsultsScreen> {
  _Range _range = _Range.today;
  Timer? _poll;

  @override
  void initState() {
    super.initState();
    _poll = Timer.periodic(const Duration(seconds: 30), (_) {
      if (_range == _Range.today) ref.invalidate(doctorConsultsProvider);
    });
  }

  @override
  void dispose() {
    _poll?.cancel();
    super.dispose();
  }

  (DateTime, DateTime) get _dates {
    final today = watToday();
    return switch (_range) {
      _Range.today => (today, today),
      _Range.next => (today.add(const Duration(days: 1)), today.add(const Duration(days: 14))),
      _Range.past => (today.subtract(const Duration(days: 14)), today.subtract(const Duration(days: 1))),
    };
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final (from, to) = _dates;
    final list = ref.watch(doctorConsultsProvider((widget.doctorId, from, to)));
    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 8, 16, 8),
          child: SizedBox(
            height: 44,
            child: ListView(
              scrollDirection: Axis.horizontal,
              children: [
                for (final (r, label) in [(_Range.today, 'Today'), (_Range.next, 'Next 14 days'), (_Range.past, 'Past')])
                  Padding(
                    padding: const EdgeInsets.only(right: 8),
                    child: KoraChip(label: label, selected: _range == r, onTap: () => setState(() => _range = r)),
                  ),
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
              onAction: () => ref.invalidate(doctorConsultsProvider),
            ),
            data: (items) {
              if (items.isEmpty) {
                return MessageView(
                  icon: Icons.event_available_outlined,
                  title: switch (_range) {
                    _Range.today => 'No consults today',
                    _Range.next => 'Nothing booked in the next two weeks',
                    _Range.past => 'No consults in the last two weeks',
                  },
                  body: _range == _Range.today ? 'Bookings appear here as patients book and pay. Check your hours if you expected some.' : null,
                );
              }
              final sorted = _range == _Range.past ? items.reversed.toList() : items;
              return RefreshIndicator(
                onRefresh: () async => ref.invalidate(doctorConsultsProvider),
                child: ListView.separated(
                  padding: const EdgeInsets.fromLTRB(16, 4, 16, 24),
                  itemCount: sorted.length,
                  separatorBuilder: (_, _) => const SizedBox(height: 10),
                  itemBuilder: (_, i) =>
                      _ConsultTile(consult: sorted[i], onTap: () => context.go('/d/${widget.doctorId}/consults/${sorted[i].id}'), muted: c.muted),
                ),
              );
            },
          ),
        ),
      ],
    );
  }
}

class _ConsultTile extends StatelessWidget {
  const _ConsultTile({required this.consult, required this.onTap, required this.muted});
  final DoctorConsult consult;
  final VoidCallback onTap;
  final Color muted;

  @override
  Widget build(BuildContext context) {
    final x = consult;
    final who = Row(
      children: [
        KoraIcon(_modeIcon(x.mode), size: 18, color: muted),
        const SizedBox(width: 6),
        Expanded(
          child: Text(
            x.forLabel == null ? x.patient : 'For ${x.forLabel}',
            style: context.text.titleSmall,
            overflow: TextOverflow.ellipsis,
            maxLines: 2,
          ),
        ),
      ],
    );
    final reason = x.reason != null && x.reason!.isNotEmpty
        ? Padding(
            padding: const EdgeInsets.only(top: 4),
            child: Text(
              x.reason!,
              maxLines: 2,
              overflow: TextOverflow.ellipsis,
              style: TextStyle(color: muted),
            ),
          )
        : null;
    // With the phone's text enlarged, the time, the person and the status no longer fit side by side: stack them.
    if (MediaQuery.textScalerOf(context).scale(1) > 1.3) {
      return SurfaceCard(
        onTap: onTap,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Wrap(
              spacing: 12,
              runSpacing: 6,
              crossAxisAlignment: WrapCrossAlignment.center,
              children: [
                Text(watTime(x.startsAt), style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w700)),
                Text(DateFormat('EEE d MMM').format(toWat(x.startsAt)), style: TextStyle(color: muted)),
                StatusPill(humanStatus(x.status), tone: StatusPill.toneFor(x.status)),
              ],
            ),
            const SizedBox(height: 8),
            who,
            ?reason,
          ],
        ),
      );
    }
    return SurfaceCard(
      onTap: onTap,
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Container(
            width: 84,
            margin: const EdgeInsets.only(right: 14),
            padding: const EdgeInsets.symmetric(vertical: 10),
            decoration: BoxDecoration(color: context.colors.primarySoft, borderRadius: BorderRadius.circular(18)),
            child: Column(
              children: [
                Text(watTime(x.startsAt), style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700)),
                Text(DateFormat('EEE d MMM').format(toWat(x.startsAt)), style: TextStyle(color: context.colors.muted, fontSize: 11.5)),
              ],
            ),
          ),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    KoraIcon(_modeIcon(x.mode), size: 18, color: muted),
                    const SizedBox(width: 6),
                    Expanded(
                      child: Text(
                        x.forLabel == null ? x.patient : 'For ${x.forLabel}',
                        style: context.text.titleSmall,
                        overflow: TextOverflow.ellipsis,
                      ),
                    ),
                  ],
                ),
                if (x.reason != null && x.reason!.isNotEmpty)
                  Padding(
                    padding: const EdgeInsets.only(top: 4),
                    child: Text(
                      x.reason!,
                      maxLines: 2,
                      overflow: TextOverflow.ellipsis,
                      style: TextStyle(color: muted),
                    ),
                  ),
              ],
            ),
          ),
          const SizedBox(width: 8),
          StatusPill(humanStatus(x.status), tone: StatusPill.toneFor(x.status)),
        ],
      ),
    );
  }

  static String _modeIcon(String mode) => switch (mode) {
    'video' => KoraIcons.cam,
    'chat' => KoraIcons.ai,
    _ => KoraIcons.user,
  };
}
