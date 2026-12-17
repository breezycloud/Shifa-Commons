import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:intl/intl.dart';

import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../admin_models.dart';
import '../admin_providers.dart';
import '../admin_shell.dart';
import '../../core/widgets/actions.dart';

/// What the platform owes a pharmacy, doctor or lab for a period: the basis for payouts.
class StatementsScreen extends ConsumerStatefulWidget {
  const StatementsScreen({super.key});

  @override
  ConsumerState<StatementsScreen> createState() => _StatementsScreenState();
}

class _StatementsScreenState extends ConsumerState<StatementsScreen> {
  String _kind = 'pharmacy';
  VendorRef? _vendor;
  late DateTimeRange _range = () {
    final t = watToday();
    return DateTimeRange(start: DateTime(t.year, t.month), end: t);
  }();

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final f = DateFormat('d MMM yyyy');
    final vendors = ref.watch(vendorsProvider(_kind));
    return AdminPage(
      title: 'Statements',
      subtitle: 'Credits are sales after commission; debits are refunds taken back',
      child: ListView(
        padding: const EdgeInsets.fromLTRB(24, 8, 24, 32),
        children: [
          Wrap(
            spacing: 12,
            runSpacing: 12,
            crossAxisAlignment: WrapCrossAlignment.center,
            children: [
              SegmentedButton<String>(
                segments: const [
                  ButtonSegment(value: 'pharmacy', label: Text('Pharmacies')),
                  ButtonSegment(value: 'doctor', label: Text('Doctors')),
                  ButtonSegment(value: 'lab', label: Text('Labs')),
                ],
                selected: {_kind},
                onSelectionChanged: (s) => setState(() {
                  _kind = s.first;
                  _vendor = null;
                }),
              ),
              SizedBox(
                width: 320,
                child: vendors.when(
                  loading: () => const LinearProgressIndicator(),
                  error: (e, _) => Text(ApiException.from(e).message, style: TextStyle(color: c.danger)),
                  data: (list) => DropdownButtonFormField<String>(
                    initialValue: _vendor?.id,
                    isExpanded: true,
                    decoration: const InputDecoration(labelText: 'Vendor'),
                    items: [
                      for (final v in list) DropdownMenuItem(value: v.id, child: Text('${v.name}${v.status == 'active' ? '' : ' (${v.status})'}')),
                    ],
                    onChanged: (id) => setState(() => _vendor = list.firstWhere((v) => v.id == id)),
                  ),
                ),
              ),
              OutlinedButton.icon(
                onPressed: () async {
                  final t = watToday();
                  final picked = await showDateRangePicker(context: context, initialDateRange: _range, firstDate: DateTime(t.year - 2), lastDate: t);
                  if (picked != null) setState(() => _range = picked);
                },
                icon: const Icon(Icons.date_range_outlined),
                label: Text('${f.format(_range.start)} – ${f.format(_range.end)}'),
              ),
            ],
          ),
          const SizedBox(height: 20),
          if (_vendor == null)
            Text('Choose a vendor to see their statement.', style: TextStyle(color: c.muted))
          else
            ref
                .watch(vendorStatementProvider((_kind, _vendor!.id, _range.start, _range.end)))
                .when(
                  loading: () => const LoadingView(),
                  error: (e, _) => Text(ApiException.from(e).message, style: TextStyle(color: c.danger)),
                  data: (s) => Column(
                    crossAxisAlignment: CrossAxisAlignment.stretch,
                    children: [
                      SurfaceCard(
                        child: Column(
                          children: [
                            Fact('Credits (owed)', naira(s.creditsKobo)),
                            Fact('Debits (refunds)', naira(s.debitsKobo)),
                            Fact('Net to pay', naira(s.netKobo)),
                          ],
                        ),
                      ),
                      const SizedBox(height: 12),
                      SurfaceCard(
                        padding: EdgeInsets.zero,
                        child: s.lines.isEmpty
                            ? Padding(
                                padding: const EdgeInsets.all(18),
                                child: Text('No entries in this period.', style: TextStyle(color: c.muted)),
                              )
                            : Column(
                                children: [
                                  for (final (i, l) in s.lines.indexed) ...[
                                    if (i > 0) Divider(height: 1, color: c.line),
                                    ListTile(
                                      dense: true,
                                      title: Text(l.memo.isEmpty ? (l.isCredit ? 'Sale' : 'Refund') : l.memo),
                                      subtitle: Text(watDateTime(l.at)),
                                      trailing: Text(
                                        '${l.isCredit ? '+' : '−'}${naira(l.amountKobo)}',
                                        style: TextStyle(fontWeight: FontWeight.w700, color: l.isCredit ? c.ink : c.danger),
                                      ),
                                    ),
                                  ],
                                ],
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
