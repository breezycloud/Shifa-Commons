import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/api/api_client.dart';
import '../core/api/api_error.dart';
import '../core/api/models.dart';
import '../core/location.dart';
import 'rider_location.dart';
import 'rider_models.dart';

/// Null when this account is not a registered rider.
final riderProfileProvider = FutureProvider.autoDispose<RiderProfile?>((ref) async {
  final api = ref.read(apiClientProvider);
  Future<RiderProfile?> load() async {
    try {
      return RiderProfile.fromJson(await api.get<Map<String, dynamic>>('/rider/me'));
    } on ApiException catch (e) {
      if (e.status == 404) return null;
      rethrow;
    }
  }

  try {
    return await load();
  } on ApiException catch (e) {
    // Registered after this session started: the token lacks the rider role until refreshed.
    if (e.status != 403) rethrow;
    await api.refreshSession();
    try {
      return await load();
    } on ApiException catch (e) {
      if (e.status == 403) return null;
      rethrow;
    }
  }
});

final activeJobsProvider = FutureProvider.autoDispose<List<ActiveJob>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/rider/jobs/active');
  return [for (final r in rows) ActiveJob.fromJson(r as Json)];
});

final offersProvider = FutureProvider.autoDispose<List<RiderOffer>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/rider/jobs/available');
  return [for (final r in rows) RiderOffer.fromJson(r as Json)];
});

final earningsProvider = FutureProvider.autoDispose<RiderEarnings>((ref) async {
  return RiderEarnings.fromJson(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/rider/earnings'));
});

final historyProvider = FutureProvider.autoDispose<List<DeliveredJob>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/rider/jobs/history', query: {'limit': 100});
  return [for (final r in rows) DeliveredJob.fromJson(r as Json)];
});

class ShiftState {
  const ShiftState({this.online = false, this.busy = false, this.lastFix, this.error});
  final bool online, busy;
  final Fix? lastFix;
  final String? error;

  ShiftState copy({bool? online, bool? busy, Fix? lastFix, String? error, bool clearError = false}) => ShiftState(
    online: online ?? this.online,
    busy: busy ?? this.busy,
    lastFix: lastFix ?? this.lastFix,
    error: clearError ? null : error ?? this.error,
  );
}

/// Counts opened payout notifications; Home listens to show the Earnings tab.
final earningsAlertProvider = NotifierProvider<EarningsAlerts, int>(EarningsAlerts.new);

class EarningsAlerts extends Notifier<int> {
  @override
  int build() => 0;

  void opened() => state++;
}

/// Counts opened job alerts; Home listens to show the Jobs tab with fresh offers.
final jobAlertProvider = NotifierProvider<JobAlerts, int>(JobAlerts.new);

class JobAlerts extends Notifier<int> {
  @override
  int build() => 0;

  void opened() => state++;
}

final shiftProvider = NotifierProvider<RiderShift, ShiftState>(RiderShift.new);

/// Going online tells dispatch where you are; while online the app sends your position every
/// [pingEvery] (tagged with the job you carry, so its customer sees you move).
class RiderShift extends Notifier<ShiftState> {
  static const pingEvery = Duration(seconds: 10);
  StreamSubscription<Fix>? _watch;
  Timer? _ping;

  @override
  ShiftState build() {
    ref.onDispose(_stop);
    return const ShiftState();
  }

  void _stop() {
    _watch?.cancel();
    _watch = null;
    _ping?.cancel();
    _ping = null;
  }

  Future<void> goOnline() async {
    if (state.busy) return;
    state = state.copy(busy: true, clearError: true);
    try {
      final locator = ref.read(riderLocatorProvider);
      final fix = await locator.current();
      await ref.read(apiClientProvider).post<void>('/rider/status', body: {'online': true, 'lat': fix.lat, 'lng': fix.lng});
      state = state.copy(online: true, lastFix: fix);
      _stop();
      _watch = locator.watch().listen((f) => state = state.copy(lastFix: f), onError: (Object _) {});
      _ping = Timer.periodic(pingEvery, (_) => _sendPing());
      ref.invalidate(offersProvider);
    } on LocationUnavailable catch (e) {
      state = state.copy(error: e.message);
    } on ApiException catch (e) {
      state = state.copy(error: e.message);
    } finally {
      state = state.copy(busy: false);
    }
  }

  Future<void> goOffline() async {
    if (state.busy) return;
    state = state.copy(busy: true, clearError: true);
    try {
      final fix = state.lastFix ?? await ref.read(riderLocatorProvider).current();
      await ref.read(apiClientProvider).post<void>('/rider/status', body: {'online': false, 'lat': fix.lat, 'lng': fix.lng});
      _stop();
      state = state.copy(online: false);
    } on LocationUnavailable catch (e) {
      state = state.copy(error: e.message);
    } on ApiException catch (e) {
      state = state.copy(error: e.message);
    } finally {
      state = state.copy(busy: false);
    }
  }

  Future<void> _sendPing() async {
    final fix = state.lastFix;
    if (fix == null) return;
    final job = ref.read(activeJobsProvider).value?.firstOrNull;
    try {
      await ref.read(apiClientProvider).post<void>('/rider/location', body: {'lat': fix.lat, 'lng': fix.lng, 'jobId': job?.id});
    } on ApiException {
      // Missed pings are fine: the next one follows in a few seconds.
    }
  }
}

/// A failed delivery the rider still has to take back; it clears when the pharmacy confirms receipt.
class ReturnTrip {
  const ReturnTrip({required this.orderId, required this.pharmacyName, this.pharmacyAddress});
  final String orderId, pharmacyName;
  final String? pharmacyAddress;

  factory ReturnTrip.fromJson(Json j) =>
      ReturnTrip(orderId: j['orderId'] as String, pharmacyName: j['pharmacyName'] as String, pharmacyAddress: j['pharmacyAddress'] as String?);
}

final returnTripsProvider = FutureProvider.autoDispose<List<ReturnTrip>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/rider/jobs/returning');
  return [for (final r in rows) ReturnTrip.fromJson(r as Json)];
});
