import '../../core/widgets/kora_bar.dart';
import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'catalogue_providers.dart';

class SearchScreen extends ConsumerStatefulWidget {
  const SearchScreen({super.key, this.initialQuery = ''});
  final String initialQuery;

  @override
  ConsumerState<SearchScreen> createState() => _SearchScreenState();
}

class _SearchScreenState extends ConsumerState<SearchScreen> {
  late final _field = TextEditingController(text: widget.initialQuery);
  late String _query = widget.initialQuery;
  Timer? _debounce;

  @override
  void dispose() {
    _debounce?.cancel();
    _field.dispose();
    super.dispose();
  }

  void _onChanged(String value) {
    _debounce?.cancel();
    _debounce = Timer(const Duration(milliseconds: 350), () => setState(() => _query = value));
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final place = ref.watch(placeProvider);
    final results = ref.watch(searchProvider(_query));
    return Scaffold(
      appBar: const KoraAppBar(title: 'Search medicines'),
      body: ListView(
        padding: const EdgeInsets.fromLTRB(16, 8, 16, 32),
        children: [
          TextField(
            controller: _field,
            autofocus: widget.initialQuery.isEmpty,
            textInputAction: TextInputAction.search,
            decoration: InputDecoration(
              hintText: 'Paracetamol, Amlodipine, Vitamin C…',
              prefixIcon: const Icon(Icons.search_rounded),
              suffixIcon: _field.text.isEmpty
                  ? null
                  : IconButton(
                      tooltip: 'Clear',
                      icon: const Icon(Icons.close_rounded),
                      onPressed: () => setState(() {
                        _field.clear();
                        _query = '';
                      }),
                    ),
            ),
            onChanged: _onChanged,
            onSubmitted: (v) => setState(() => _query = v),
          ),
          const SizedBox(height: 8),
          Text(
            place.isFallback
                ? 'In stock within 15 km of ${place.label}. Add an address for nearer results.'
                : 'In stock within 15 km of ${place.label}',
            style: TextStyle(color: c.muted, fontSize: 13),
          ),
          const SizedBox(height: 16),
          if (_query.trim().length < 2)
            const MessageView(icon: Icons.search_rounded, title: 'Type at least 2 letters', body: 'Spelling mistakes are fine: we match close names.')
          else
            results.when(
              loading: () => const LoadingView(),
              error: (e, _) => MessageView(
                icon: Icons.wifi_off_rounded,
                title: ApiException.from(e).message,
                actionLabel: 'Try again',
                onAction: () => ref.invalidate(searchProvider(_query)),
              ),
              data: (hits) => hits.isEmpty
                  ? MessageView(
                      icon: Icons.inventory_2_outlined,
                      title: 'Nothing in stock nearby',
                      body: 'No pharmacy near ${place.label} has "$_query" in stock right now.',
                    )
                  : Column(
                      children: [
                        for (final h in hits)
                          Padding(
                            padding: const EdgeInsets.only(bottom: 10),
                            child: SurfaceCard(
                              onTap: () => context.push('/product/${h.productId}'),
                              child: Row(
                                children: [
                                  Container(
                                    width: 48,
                                    height: 48,
                                    decoration: BoxDecoration(color: c.primarySoft, borderRadius: BorderRadius.circular(14)),
                                    child: Icon(Icons.medication_rounded, color: c.ink),
                                  ),
                                  const SizedBox(width: 14),
                                  Expanded(
                                    child: Column(
                                      crossAxisAlignment: CrossAxisAlignment.start,
                                      children: [
                                        Text([h.name, if (h.strength != null) h.strength].join(' '), style: context.text.titleMedium),
                                        Text(
                                          '${h.pharmacyCount} pharmacies · nearest ${h.nearestKm} km${h.packSize != null ? ' · ${h.packSize}' : ''}',
                                          style: TextStyle(color: c.muted, fontSize: 13),
                                        ),
                                      ],
                                    ),
                                  ),
                                  Column(
                                    crossAxisAlignment: CrossAxisAlignment.end,
                                    children: [
                                      Text(
                                        h.minPriceKobo == h.maxPriceKobo ? naira(h.minPriceKobo) : 'from ${naira(h.minPriceKobo)}',
                                        style: const TextStyle(fontWeight: FontWeight.w800),
                                      ),
                                      if (h.rxRequired)
                                        const Padding(
                                          padding: EdgeInsets.only(top: 4),
                                          child: StatusPill('Prescription', tone: Tone.bad),
                                        ),
                                    ],
                                  ),
                                ],
                              ),
                            ),
                          ),
                      ],
                    ),
            ),
        ],
      ),
    );
  }
}
