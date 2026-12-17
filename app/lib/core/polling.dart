import 'dart:async';

/// Re-reads a payable's status: every 3 s while payment is being confirmed (so the Pay button
/// gives way to the confirmed state quickly after checkout), otherwise every [every] while it is
/// still moving. [onTick] runs on every tick (e.g. to refresh "opens at" times).
Timer pollStatus({
  required String? Function() status,
  required bool Function(String status) moving,
  required void Function() refresh,
  required Duration every,
  void Function()? onTick,
}) {
  const fast = Duration(seconds: 3);
  final slowTicks = (every.inMilliseconds / fast.inMilliseconds).ceil();
  var tick = 0;
  return Timer.periodic(fast, (_) {
    tick++;
    final s = status();
    if (s == 'pending_payment' || (tick % slowTicks == 0 && (s == null || moving(s)))) refresh();
    onTick?.call();
  });
}
