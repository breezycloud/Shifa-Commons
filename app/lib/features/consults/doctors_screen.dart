import '../../core/widgets/kora_bar.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/product_art.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'consult_providers.dart';

class DoctorsScreen extends ConsumerStatefulWidget {
  const DoctorsScreen({super.key});

  @override
  ConsumerState<DoctorsScreen> createState() => _DoctorsScreenState();
}

class _DoctorsScreenState extends ConsumerState<DoctorsScreen> {
  String? _specialty;

  @override
  Widget build(BuildContext context) {
    final doctors = ref.watch(doctorsProvider);
    return Scaffold(
      appBar: KoraAppBar(
        title: 'See a doctor',
        actionSvg: KoraIcons.clock,
        actionTooltip: 'My consultations',
        onAction: () => context.push('/consults'),
      ),
      body: doctors.when(
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(doctorsProvider),
        ),
        data: (all) {
          if (all.isEmpty) {
            return const MessageView(icon: Icons.medical_services_outlined, title: 'No doctors available yet', body: 'Check back soon.');
          }
          final specialties = {for (final d in all) d.specialty}.toList()..sort();
          final shown = _specialty == null ? all : all.where((d) => d.specialty == _specialty).toList();
          return Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 720),
              child: ListView(
                padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
                children: [
                  SizedBox(
                    height: 44,
                    child: ListView(
                      scrollDirection: Axis.horizontal,
                      children: [
                        for (final s in [null, ...specialties])
                          Padding(
                            padding: const EdgeInsets.only(right: 8),
                            child: KoraChip(label: s ?? 'All', selected: _specialty == s, onTap: () => setState(() => _specialty = s)),
                          ),
                      ],
                    ),
                  ),
                  const SizedBox(height: 12),
                  for (final d in shown) ...[
                    DoctorCard(
                      doctor: d,
                      onTap: () => context.push('/doctors/book', extra: d),
                    ),
                    const SizedBox(height: 12),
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

String initials(String name) {
  final parts = name.replaceFirst(RegExp(r'^Dr\.?\s+'), '').split(RegExp(r'\s+')).where((p) => p.isNotEmpty).toList();
  return parts.take(2).map((p) => p[0].toUpperCase()).join();
}

class DoctorCard extends StatelessWidget {
  const DoctorCard({super.key, required this.doctor, this.onTap});
  final Doctor doctor;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final d = doctor;
    // With the phone's text enlarged the fee no longer fits beside the details: it moves underneath them.
    final large = MediaQuery.textScalerOf(context).scale(1) > 1.3;
    return SurfaceCard(
      onTap: onTap,
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Container(
            width: 56,
            height: 56,
            alignment: Alignment.center,
            decoration: BoxDecoration(color: ProductTone.of(d.fullName).tile, borderRadius: BorderRadius.circular(20)),
            child: Text(initials(d.fullName), style: TextStyle(color: c.ink, fontWeight: FontWeight.w700, fontSize: 17)),
          ),
          const SizedBox(width: 14),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Flexible(
                      child: Text(d.fullName, style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w600), overflow: TextOverflow.ellipsis),
                    ),
                    if (d.verified) ...[
                      const SizedBox(width: 4),
                      Tooltip(
                        message: 'Licence checked with MDCN',
                        child: Icon(Icons.verified_rounded, size: 18, color: c.primary),
                      ),
                    ],
                  ],
                ),
                Text([d.specialty, if (d.facility != null) d.facility].join(' · '), style: TextStyle(color: c.muted, fontSize: 13)),
                const SizedBox(height: 8),
                Wrap(
                  spacing: 6,
                  runSpacing: 6,
                  children: [
                    for (final m in d.modes) StatusPill(consultModeLabel(m)),
                    if (d.rating > 0) StatusPill('★ ${d.rating.toStringAsFixed(1)}'),
                  ],
                ),
                if (large)
                  Padding(
                    padding: const EdgeInsets.only(top: 8),
                    child: Text('${naira(d.feeKobo)} per consult', style: const TextStyle(fontWeight: FontWeight.w700)),
                  ),
              ],
            ),
          ),
          if (!large) ...[
            const SizedBox(width: 8),
            Column(
              crossAxisAlignment: CrossAxisAlignment.end,
              children: [
                Text(naira(d.feeKobo), style: const TextStyle(fontWeight: FontWeight.w700)),
                Text('per consult', style: TextStyle(color: c.muted, fontSize: 12)),
              ],
            ),
          ],
        ],
      ),
    );
  }
}
