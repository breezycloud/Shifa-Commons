import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:url_launcher/url_launcher.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/widgets/widgets.dart';

final refillPlansProvider = FutureProvider.autoDispose<List<RefillPlan>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/refill-plans');
  return [for (final r in rows) RefillPlan.fromJson(r as Json)];
});

final refillRunsProvider = FutureProvider.autoDispose.family<List<RefillRun>, String>((ref, planId) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/refill-plans/$planId/runs');
  return [for (final r in rows) RefillRun.fromJson(r as Json)];
});

/// Saved cards (from "save my card" at checkout) and bank mandates that can be charged again.
final paymentMethodsProvider = FutureProvider.autoDispose<List<PaymentMethod>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/payment-methods');
  return [for (final r in rows) PaymentMethod.fromJson(r as Json)];
});

/// Why a refill is waiting for the patient, and what fixes it.
enum HoldFix { acceptPrice, changePayment, newPrescription, retry }

(String, HoldFix) explainHold(RefillPlan p) => switch (p.holdReason) {
  'price_increase' => ('The price went up by more than your ${p.maxPriceIncreasePercent}% limit, so we did not charge you.', HoldFix.acceptPrice),
  'payment_failed' => ('We could not charge your payment method.', HoldFix.changePayment),
  'payment_method_unavailable' => ('Your payment method was removed or can no longer be charged.', HoldFix.changePayment),
  'prescription_invalid' => ('Your prescription has expired or has no refills left.', HoldFix.newPrescription),
  'out_of_stock' => ('The pharmacy did not have enough stock.', HoldFix.retry),
  'pharmacy_unavailable' => ('The pharmacy is not taking orders right now.', HoldFix.retry),
  _ => ('This refill needs your attention.', HoldFix.retry),
};

/// Sets up a bank direct-debit mandate. Returns the new payment method id once the bank approved it,
/// or null if the customer has not finished (they can come back; pending mandates are re-checked).
Future<String?> addBankMandate(BuildContext context, WidgetRef ref) async {
  final api = ref.read(apiClientProvider);
  final started = await api.post<Map<String, dynamic>>('/payment-methods/mandates');
  final reference = started['reference'] as String;
  final url = started['redirectUrl'] as String;

  if (url.startsWith('https://')) {
    await launchUrl(Uri.parse(url), mode: LaunchMode.externalApplication);
    if (!context.mounted) return null;
    final done = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: const Text('Approve with your bank'),
        content: const Text('Finish the approval in the page that opened, then come back here.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Later')),
          FilledButton(style: compactButton, onPressed: () => Navigator.pop(ctx, true), child: const Text("I've approved it")),
        ],
      ),
    );
    if (done != true) return null;
  } else if (kDebugMode && url.startsWith('/api/v1/dev/')) {
    // Local API with the fake gateway: approve the mandate the way the bank would.
    await api.post<void>(url.substring('/api/v1'.length));
  } else {
    throw ApiException(status: 0, code: 'unexpected_mandate', message: 'Bank setup could not be started. Try again.');
  }

  final state = await api.get<Map<String, dynamic>>('/payment-methods/mandates/$reference');
  ref.invalidate(paymentMethodsProvider);
  return state['status'] == 'active' ? state['paymentAuthorizationId'] as String? : null;
}
