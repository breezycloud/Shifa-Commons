import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:intl/intl.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../partner_models.dart';
import '../partner_providers.dart';
import 'rx_review_screen.dart';

enum _Filter { all, low, out, expiring }

/// The pharmacy's price list and stock. Patients only see products with stock above zero.
class StockScreen extends ConsumerStatefulWidget {
  const StockScreen({super.key, required this.pharmacyId});
  final String pharmacyId;

  @override
  ConsumerState<StockScreen> createState() => _StockScreenState();
}

class _StockScreenState extends ConsumerState<StockScreen> {
  static const _expirySoon = Duration(days: 90);
  final _search = TextEditingController();
  Timer? _debounce;
  String _q = '';
  _Filter _filter = _Filter.all;

  @override
  void dispose() {
    _debounce?.cancel();
    _search.dispose();
    super.dispose();
  }

  Future<void> _edit({required String productId, required String name, Listing? current}) async {
    final saved = await showModalBottomSheet<bool>(
      useRootNavigator: true,
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (_) => _ListingEditor(pharmacyId: widget.pharmacyId, productId: productId, name: name, current: current),
    );
    if (saved == true) {
      ref.invalidate(listingsProvider);
      ref.invalidate(catalogueProvider);
      if (mounted) showMessage(context, current == null ? 'Added $name' : 'Saved $name');
    }
  }

  Future<void> _add() async {
    final chosen = await showModalBottomSheet<CatalogueItem>(
      useRootNavigator: true,
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (_) => ProductPicker(pharmacyId: widget.pharmacyId, unlistedOnly: true),
    );
    if (chosen != null) await _edit(productId: chosen.productId, name: chosen.name);
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final listings = ref.watch(listingsProvider((widget.pharmacyId, _q)));
    return Scaffold(
      backgroundColor: Colors.transparent,
      floatingActionButton: FloatingActionButton.extended(onPressed: _add, icon: const Icon(Icons.add_rounded), label: const Text('Add product')),
      body: Column(
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 12, 16, 4),
            child: TextField(
              controller: _search,
              decoration: const InputDecoration(prefixIcon: Icon(Icons.search_rounded), hintText: 'Search your stock'),
              onChanged: (v) {
                _debounce?.cancel();
                _debounce = Timer(const Duration(milliseconds: 300), () => setState(() => _q = v));
              },
            ),
          ),
          SizedBox(
            height: 48,
            child: ListView(
              scrollDirection: Axis.horizontal,
              padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 6),
              children: [
                for (final (f, label) in [
                  (_Filter.all, 'All'),
                  (_Filter.low, 'Low stock'),
                  (_Filter.out, 'Out of stock'),
                  (_Filter.expiring, 'Expires in 90 days'),
                ])
                  Padding(
                    padding: const EdgeInsets.only(right: 8),
                    child: ChoiceChip(label: Text(label), selected: _filter == f, onSelected: (_) => setState(() => _filter = f)),
                  ),
              ],
            ),
          ),
          Expanded(
            child: listings.when(
              skipLoadingOnReload: true,
              loading: () => const LoadingView(),
              error: (e, _) => MessageView(
                icon: Icons.wifi_off_rounded,
                title: ApiException.from(e).message,
                actionLabel: 'Try again',
                onAction: () => ref.invalidate(listingsProvider),
              ),
              data: (all) {
                final shown = all
                    .where(
                      (l) => switch (_filter) {
                        _Filter.all => true,
                        _Filter.low => l.lowStock,
                        _Filter.out => l.outOfStock,
                        _Filter.expiring => l.expiresWithin(_expirySoon),
                      },
                    )
                    .toList();
                if (all.isEmpty && _q.isEmpty) {
                  return MessageView(
                    icon: Icons.inventory_2_outlined,
                    title: 'Add your first products',
                    body: 'Patients near you find products you list with stock. Set your own prices.',
                    actionLabel: 'Add product',
                    onAction: _add,
                  );
                }
                if (shown.isEmpty) {
                  return Center(
                    child: Text('Nothing here.', style: TextStyle(color: c.muted)),
                  );
                }
                return ListView.separated(
                  padding: const EdgeInsets.fromLTRB(16, 4, 16, 96),
                  itemCount: shown.length,
                  separatorBuilder: (_, _) => Divider(height: 1, color: c.line),
                  itemBuilder: (_, i) {
                    final l = shown[i];
                    return ListTile(
                      contentPadding: const EdgeInsets.symmetric(horizontal: 4),
                      title: Text(l.productName, style: const TextStyle(fontWeight: FontWeight.w600)),
                      subtitle: Wrap(
                        spacing: 6,
                        runSpacing: 4,
                        children: [
                          StatusPill(
                            l.outOfStock ? 'Out of stock' : '${l.stockQty} in stock',
                            tone: l.outOfStock
                                ? Tone.bad
                                : l.lowStock
                                ? Tone.warn
                                : Tone.neutral,
                          ),
                          if (l.expiresOn != null)
                            StatusPill(
                              'Exp ${DateFormat('MMM yyyy').format(l.expiresOn!)}',
                              tone: l.expiresWithin(Duration.zero)
                                  ? Tone.bad
                                  : l.expiresWithin(_expirySoon)
                                  ? Tone.warn
                                  : Tone.neutral,
                            ),
                        ],
                      ),
                      trailing: Text(naira(l.priceKobo), style: const TextStyle(fontWeight: FontWeight.w700)),
                      onTap: () => _edit(productId: l.productId, name: l.productName, current: l),
                    );
                  },
                );
              },
            ),
          ),
        ],
      ),
    );
  }
}

class _ListingEditor extends ConsumerStatefulWidget {
  const _ListingEditor({required this.pharmacyId, required this.productId, required this.name, this.current});
  final String pharmacyId, productId, name;
  final Listing? current;

  @override
  ConsumerState<_ListingEditor> createState() => _ListingEditorState();
}

class _ListingEditorState extends ConsumerState<_ListingEditor> {
  final _form = GlobalKey<FormState>();
  late final _price = TextEditingController(
    text: widget.current == null ? '' : (widget.current!.priceKobo / 100).toStringAsFixed(2).replaceAll('.00', ''),
  );
  late final _stock = TextEditingController(text: widget.current?.stockQty.toString() ?? '');
  late DateTime? _expiry = widget.current?.expiresOn;
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _price.dispose();
    _stock.dispose();
    super.dispose();
  }

  Future<void> _save() async {
    if (!_form.currentState!.validate()) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref
          .read(apiClientProvider)
          .put<void>(
            '/partner/pharmacies/${widget.pharmacyId}/listings/${widget.productId}',
            body: {
              'priceKobo': (double.parse(_price.text.replaceAll(',', '')) * 100).round(),
              'stockQty': int.parse(_stock.text),
              'expiresOn': _expiry == null ? null : DateFormat('yyyy-MM-dd').format(_expiry!),
            },
          );
      if (mounted) Navigator.pop(context, true);
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return SafeArea(
      child: Padding(
        padding: EdgeInsets.fromLTRB(16, 0, 16, 16 + MediaQuery.viewInsetsOf(context).bottom),
        child: Form(
          key: _form,
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Text(widget.name, style: context.text.titleLarge),
              const SizedBox(height: 16),
              Row(
                children: [
                  Expanded(
                    child: TextFormField(
                      controller: _price,
                      autofocus: widget.current == null,
                      keyboardType: const TextInputType.numberWithOptions(decimal: true),
                      inputFormatters: [FilteringTextInputFormatter.allow(RegExp(r'[0-9.,]'))],
                      decoration: const InputDecoration(labelText: 'Price', prefixText: '₦ '),
                      validator: (v) {
                        final n = double.tryParse((v ?? '').replaceAll(',', ''));
                        return n == null || n <= 0 ? 'Enter a price' : null;
                      },
                    ),
                  ),
                  const SizedBox(width: 12),
                  Expanded(
                    child: TextFormField(
                      controller: _stock,
                      keyboardType: TextInputType.number,
                      inputFormatters: [FilteringTextInputFormatter.digitsOnly],
                      decoration: const InputDecoration(labelText: 'In stock'),
                      validator: (v) => int.tryParse(v ?? '') == null ? 'Enter a number' : null,
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 12),
              ListTile(
                contentPadding: EdgeInsets.zero,
                leading: const Icon(Icons.event_outlined),
                title: Text(_expiry == null ? 'Expiry date (optional)' : 'Expires ${DateFormat('d MMM yyyy').format(_expiry!)}'),
                subtitle: const Text('Earliest expiry on the shelf. Helps you rotate stock.'),
                trailing: _expiry == null
                    ? null
                    : IconButton(tooltip: 'Clear', onPressed: () => setState(() => _expiry = null), icon: const Icon(Icons.close)),
                onTap: () async {
                  final now = DateTime.now();
                  final picked = await showDatePicker(
                    context: context,
                    initialDate: _expiry ?? now.add(const Duration(days: 365)),
                    firstDate: now.subtract(const Duration(days: 365)),
                    lastDate: now.add(const Duration(days: 365 * 6)),
                  );
                  if (picked != null) setState(() => _expiry = picked);
                },
              ),
              if (_error != null) Text(_error!, style: TextStyle(color: c.danger)),
              const SizedBox(height: 12),
              FilledButton(onPressed: _busy ? null : _save, child: Text(_busy ? 'Saving…' : 'Save')),
            ],
          ),
        ),
      ),
    );
  }
}
