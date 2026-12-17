import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_error.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'refill_providers.dart';

/// Radio list of reusable payment methods plus "add a bank account".
class PaymentMethodPicker extends ConsumerStatefulWidget {
  const PaymentMethodPicker({super.key, required this.selected, required this.onChanged});
  final String? selected;
  final ValueChanged<String> onChanged;

  @override
  ConsumerState<PaymentMethodPicker> createState() => _PaymentMethodPickerState();
}

class _PaymentMethodPickerState extends ConsumerState<PaymentMethodPicker> {
  bool _adding = false;

  Future<void> _addBank() async {
    setState(() => _adding = true);
    try {
      final id = await addBankMandate(context, ref);
      if (id != null) {
        widget.onChanged(id);
      } else if (mounted) {
        showMessage(context, 'Not approved yet. It will appear here once your bank confirms.');
      }
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _adding = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return ref
        .watch(paymentMethodsProvider)
        .when(
          loading: () => const LoadingView(),
          error: (e, _) => Text(ApiException.from(e).message, style: TextStyle(color: c.danger)),
          data: (methods) => Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              if (methods.isEmpty)
                Padding(
                  padding: const EdgeInsets.only(bottom: 4),
                  child: Text(
                    'No saved payment method. Tick "Save my card for refills" at checkout, or link a bank account for direct debit.',
                    style: TextStyle(color: c.muted, fontSize: 13),
                  ),
                ),
              RadioGroup<String>(
                groupValue: widget.selected,
                onChanged: (v) {
                  if (v != null) widget.onChanged(v);
                },
                child: Column(
                  children: [
                    for (final m in methods)
                      RadioListTile<String>(
                        value: m.id,
                        secondary: Icon(m.kind == 'mandate' ? Icons.account_balance_outlined : Icons.credit_card_rounded),
                        title: Text(m.label),
                        subtitle: Text(m.kind == 'mandate' ? 'Direct debit' : 'Card'),
                      ),
                  ],
                ),
              ),
              TextButton.icon(
                onPressed: _adding ? null : _addBank,
                icon: const Icon(Icons.add_rounded),
                label: Text(_adding ? 'Opening your bank…' : 'Link a bank account'),
              ),
            ],
          ),
        );
  }
}
