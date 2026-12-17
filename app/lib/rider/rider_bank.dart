import '../core/payout/payout_models.dart';

export '../core/payout/payout_models.dart';

/// The rider's own payout account and bank list, from the shared payout providers.
final riderBankProvider = payoutAccountProvider(PayoutPaths.rider.account);
