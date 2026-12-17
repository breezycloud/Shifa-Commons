import 'package:flutter/widgets.dart';

import '../../core/payout/payout_screen.dart';
import '../../core/payout/payout_models.dart';

/// Where a rider adds the bank account their earnings are paid into.
class BankScreen extends StatelessWidget {
  const BankScreen({super.key});

  @override
  Widget build(BuildContext context) => const PayoutScreen(paths: PayoutPaths.rider);
}
