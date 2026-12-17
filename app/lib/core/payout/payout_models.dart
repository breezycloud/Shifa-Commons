import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../api/api_client.dart';
import '../api/api_error.dart';
import '../api/models.dart';

class BankInfo {
  BankInfo(this.code, this.name);
  final String code, name;
  factory BankInfo.fromJson(Json j) => BankInfo(j['code'] as String, j['name'] as String);
}

/// The payout account on file. Only the last four digits ever reach the app.
class PayoutAccount {
  PayoutAccount({required this.bankName, required this.last4, required this.accountName, required this.nameMatches, required this.settling, required this.verifiedAt, this.usable = true});
  final String bankName, last4, accountName;
  final bool nameMatches;

  /// Money is sent to this account. False while a name that differs waits for operations to accept it.
  final bool settling;
  final DateTime verifiedAt;

  /// False when the account was saved for a payment provider that is no longer on: it has to be added again.
  final bool usable;

  factory PayoutAccount.fromJson(Json j) => PayoutAccount(
    bankName: j['bankName'] as String,
    last4: j['accountLast4'] as String,
    accountName: j['accountName'] as String,
    nameMatches: j['nameMatches'] as bool,
    settling: (j['settling'] as bool?) ?? (j['nameMatches'] as bool),
    verifiedAt: DateTime.parse(j['verifiedAt'] as String),
    usable: (j['usable'] as bool?) ?? true,
  );
}

class BankCheck {
  BankCheck(this.accountName, this.nameMatches);
  final String accountName;
  final bool nameMatches;
}

/// The endpoints of one payout account: a rider's, or a pharmacy's, lab's or doctor's.
class PayoutPaths {
  const PayoutPaths({required this.banks, required this.account, required this.check});
  final String banks, account, check;

  static const rider = PayoutPaths(banks: '/rider/banks', account: '/rider/bank', check: '/rider/bank/check');

  /// [kind] is 'pharmacy', 'lab' or 'doctor'.
  factory PayoutPaths.vendor(String kind, String id) {
    final base = '/partner/${switch (kind) { 'lab' => 'labs', 'doctor' => 'doctors', _ => 'pharmacies' }}/$id/payout-account';
    return PayoutPaths(banks: '$base/banks', account: base, check: '$base/check');
  }
}

final payoutBanksProvider = FutureProvider.autoDispose.family<List<BankInfo>, String>((ref, path) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>(path);
  return [for (final r in rows) BankInfo.fromJson(r as Json)];
});

/// Null until an account has been saved.
final payoutAccountProvider = FutureProvider.autoDispose.family<PayoutAccount?, String>((ref, path) async {
  try {
    return PayoutAccount.fromJson(await ref.read(apiClientProvider).get<Map<String, dynamic>>(path));
  } on ApiException catch (e) {
    if (e.status == 404) return null;
    rethrow;
  }
});
