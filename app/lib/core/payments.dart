import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:url_launcher/url_launcher.dart';

import 'api/api_client.dart';
import 'api/api_error.dart';
import 'api/models.dart';
import 'widgets/widgets.dart';

/// Starts settlement/payment for anything payable ([payPath]: /orders/{id}/pay, /consults/{id}/pay, /lab-bookings/{id}/pay):
/// supports instant zero-commission/voucher program settlement, hosted card checkout, or dev fake gateway.
Future<void> startPayment(
  BuildContext context,
  WidgetRef ref,
  String payPath, {
  required String idempotencyKey,
  bool saveCard = false,
  String? voucherCode,
}) async {
  final api = ref.read(apiClientProvider);
  final trimmedVoucher = voucherCode?.trim();
  final started = PaymentStarted.fromJson(
    await api.post<Map<String, dynamic>>(
      payPath,
      body: {
        'saveCard': saveCard,
        if (trimmedVoucher != null && trimmedVoucher.isNotEmpty) 'voucherCode': trimmedVoucher,
      },
      idempotencyKey: idempotencyKey,
    ),
  );
  final url = started.authorizationUrl;
  if (started.isProgramSettled) {
    if (context.mounted) {
      showMessage(context, started.subsidyKobo > 0 ? 'Confirmed with program voucher' : 'Confirmed in program mode');
    }
  } else if (url.startsWith('https://')) {
    // Hosted checkout (Paystack or Flutterwave). The callback URL configured on the API brings the customer back to the order.
    await launchUrl(Uri.parse(url), mode: LaunchMode.externalApplication);
  } else if (kDebugMode && url.startsWith('/api/v1/dev/')) {
    // Local API with the fake gateway: complete the checkout the way the provider would.
    await api.post<void>(url.substring('/api/v1'.length));
    if (context.mounted) showMessage(context, 'Development payment completed');
  } else {
    throw ApiException(status: 0, code: 'unexpected_checkout', message: 'Payment could not be started. Try again.');
  }
}
