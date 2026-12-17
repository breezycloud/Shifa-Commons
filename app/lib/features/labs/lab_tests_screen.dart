import '../../core/widgets/kora_bar.dart';
import '../../core/widgets/kora_icons.dart';
import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'lab_providers.dart';

/// Browse and pick tests. One booking is with one lab, so the basket holds tests from a single lab.
class LabTestsScreen extends ConsumerStatefulWidget {
  const LabTestsScreen({super.key});

  @override
  ConsumerState<LabTestsScreen> createState() => _LabTestsScreenState();
}

class _LabTestsScreenState extends ConsumerState<LabTestsScreen> {
  final _search = TextEditingController();
  Timer? _debounce;
  String _q = '';
  final _basket = <String, LabTest>{};

  @override
  void dispose() {
    _debounce?.cancel();
    _search.dispose();
    super.dispose();
  }

  void _toggle(LabTest t) {
    if (_basket.containsKey(t.id)) return setState(() => _basket.remove(t.id));
    if (_basket.isNotEmpty && _basket.values.first.labId != t.labId) {
      showMessage(context, 'One booking is with one lab. Book ${_basket.values.first.labName} first, or clear your selection.');
      return;
    }
    setState(() => _basket[t.id] = t);
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final tests = ref.watch(labTestsProvider(_q));
    final total = _basket.values.fold<int>(0, (s, t) => s + t.priceKobo);
    return Scaffold(
      appBar: KoraAppBar(
        title: 'Lab tests',
        actionSvg: KoraIcons.flask,
        actionTooltip: 'My lab bookings',
        onAction: () => context.push('/lab-bookings'),
      ),
      bottomNavigationBar: _basket.isEmpty
          ? null
          : SafeArea(
              child: Padding(
                padding: const EdgeInsets.fromLTRB(16, 8, 16, 12),
                child: Row(
                  children: [
                    Expanded(
                      child: Column(
                        mainAxisSize: MainAxisSize.min,
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(
                            '${_basket.length} test${_basket.length == 1 ? '' : 's'} · ${_basket.values.first.labName}',
                            style: TextStyle(color: c.muted),
                          ),
                          Price(total),
                        ],
                      ),
                    ),
                    TextButton(onPressed: () => setState(_basket.clear), child: const Text('Clear')),
                    const SizedBox(width: 4),
                    SizedBox(
                      width: 150,
                      child: PillCta(label: 'Continue', onPressed: () => context.push('/labs/book', extra: _basket.values.toList())),
                    ),
                  ],
                ),
              ),
            ),
      body: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 720),
          child: Column(
            children: [
              Padding(
                padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
                child: Container(
                  padding: const EdgeInsets.all(20),
                  decoration: BoxDecoration(color: c.accentSoft, borderRadius: BorderRadius.circular(28)),
                  child: Row(
                    children: [
                      Expanded(
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Eyebrow('Lab tests', color: contrastInk(c.accentSoft)),
                            const SizedBox(height: 6),
                            Text('Sample collected at home', style: TextStyle(fontSize: 22, fontWeight: FontWeight.w600, letterSpacing: -0.4, color: contrastInk(c.accentSoft))),
                          ],
                        ),
                      ),
                      Container(
                        width: 52,
                        height: 52,
                        decoration: const BoxDecoration(color: Colors.white, shape: BoxShape.circle),
                        child: const Center(child: KoraIcon(KoraIcons.flask, size: 24, color: Color(0xFF131A17))),
                      ),
                    ],
                  ),
                ),
              ),
              Padding(
                padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
                child: TextField(
                  controller: _search,
                  decoration: const InputDecoration(prefixIcon: Padding(padding: EdgeInsets.all(15), child: KoraIcon(KoraIcons.search, size: 20)), hintText: 'Search tests, e.g. malaria, HbA1c'),
                  onChanged: (v) {
                    _debounce?.cancel();
                    _debounce = Timer(const Duration(milliseconds: 300), () => setState(() => _q = v));
                  },
                ),
              ),
              Expanded(
                child: tests.when(
                  skipLoadingOnReload: true,
                  loading: () => const LoadingView(),
                  error: (e, _) => MessageView(
                    icon: Icons.wifi_off_rounded,
                    title: ApiException.from(e).message,
                    actionLabel: 'Try again',
                    onAction: () => ref.invalidate(labTestsProvider(_q)),
                  ),
                  data: (list) => list.isEmpty
                      ? const MessageView(icon: Icons.biotech_outlined, title: 'No matching tests', body: 'Try another name.')
                      : ListView.separated(
                          padding: const EdgeInsets.fromLTRB(16, 4, 16, 24),
                          itemCount: list.length,
                          separatorBuilder: (_, _) => const SizedBox(height: 10),
                          itemBuilder: (_, i) => _TestTile(test: list[i], selected: _basket.containsKey(list[i].id), onTap: () => _toggle(list[i])),
                        ),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class _TestTile extends StatelessWidget {
  const _TestTile({required this.test, required this.selected, required this.onTap});
  final LabTest test;
  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final t = test;
    return SurfaceCard(
      onTap: onTap,
      color: selected ? c.primarySoft : null,
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Icon(selected ? Icons.check_circle_rounded : Icons.add_circle_outline_rounded, color: selected ? c.ink : c.muted),
          const SizedBox(width: 12),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Flexible(child: Text(t.name, style: const TextStyle(fontSize: 16.5, fontWeight: FontWeight.w600))),
                    if (t.isPackage) ...[const SizedBox(width: 6), const StatusPill('Package', tone: Tone.info)],
                  ],
                ),
                Text(t.labName, style: TextStyle(color: c.muted, fontSize: 13)),
                const SizedBox(height: 6),
                Wrap(
                  spacing: 6,
                  runSpacing: 6,
                  children: [
                    StatusPill(t.sampleType),
                    StatusPill('Results in ${t.turnaroundHours} h'),
                    if (t.fastingHours > 0) StatusPill('Fast ${t.fastingHours} h', tone: Tone.warn),
                    if (t.homeCollection) const StatusPill('Home collection', tone: Tone.good),
                  ],
                ),
              ],
            ),
          ),
          const SizedBox(width: 8),
          Text(naira(t.priceKobo), style: const TextStyle(fontWeight: FontWeight.w700)),
        ],
      ),
    );
  }
}
