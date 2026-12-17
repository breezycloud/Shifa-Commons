// DTOs for the rider API (/rider/...).
import '../core/api/models.dart';
import '../core/format.dart';

double _d(Object? v) => (v as num).toDouble();
DateTime? _dt(Object? v) => v == null ? null : DateTime.parse(v as String);

/// What staff and customers read out (see [orderRef]).
String shortRef(String id) => orderRef(id);

class RiderProfile {
  RiderProfile({required this.vehicle, this.plate, required this.coldChain, required this.status, required this.isOnline});
  final String vehicle, status;
  final String? plate;
  final bool coldChain, isOnline;

  factory RiderProfile.fromJson(Json j) => RiderProfile(
    vehicle: j['vehicle'] as String,
    plate: j['plate'] as String?,
    coldChain: j['coldChain'] as bool,
    status: j['status'] as String,
    isOnline: j['isOnline'] as bool,
  );
}

class RiderOffer {
  RiderOffer({
    required this.id,
    required this.orderId,
    required this.pharmacyName,
    required this.pickupKm,
    required this.tripKm,
    required this.coldChain,
    required this.feeKobo,
  });
  final String id, orderId, pharmacyName;
  final double pickupKm, tripKm;
  final bool coldChain;

  /// What the rider earns for this job (their share of the delivery fee).
  final int feeKobo;

  factory RiderOffer.fromJson(Json j) => RiderOffer(
    id: j['id'] as String,
    orderId: j['orderId'] as String,
    pharmacyName: j['pharmacyName'] as String,
    pickupKm: _d(j['pickupKm']),
    tripKm: _d(j['tripKm']),
    coldChain: j['coldChain'] as bool,
    feeKobo: (j['feeKobo'] as num).toInt(),
  );
}

class ActiveJob {
  ActiveJob({
    required this.id,
    required this.orderId,
    required this.status,
    required this.coldChain,
    required this.handoverAttempts,
    this.pickedUpAt,
    required this.pickupLat,
    required this.pickupLng,
    required this.dropoffLat,
    required this.dropoffLng,
    this.dropoffLine,
    this.dropoffLandmark,
    required this.tripKm,
    required this.pharmacyName,
    this.pharmacyAddress,
    this.pharmacyPhone,
    this.customerName,
    this.customerPhone,
  });
  final String id, orderId, status, pharmacyName;
  final bool coldChain;
  final int handoverAttempts;
  final DateTime? pickedUpAt;
  final double pickupLat, pickupLng, dropoffLat, dropoffLng, tripKm;
  final String? dropoffLine, dropoffLandmark, pharmacyAddress, pharmacyPhone, customerName, customerPhone;

  bool get pickedUp => status == 'picked_up';

  /// The API locks the handover after 5 wrong codes.
  int get attemptsLeft => 5 - handoverAttempts;

  factory ActiveJob.fromJson(Json j) => ActiveJob(
    id: j['id'] as String,
    orderId: j['orderId'] as String,
    status: j['status'] as String,
    coldChain: j['coldChain'] as bool,
    handoverAttempts: (j['handoverAttempts'] as num).toInt(),
    pickedUpAt: _dt(j['pickedUpAt']),
    pickupLat: _d(j['pickupLat']),
    pickupLng: _d(j['pickupLng']),
    dropoffLat: _d(j['dropoffLat']),
    dropoffLng: _d(j['dropoffLng']),
    dropoffLine: j['dropoffLine'] as String?,
    dropoffLandmark: j['dropoffLandmark'] as String?,
    tripKm: _d(j['tripKm']),
    pharmacyName: j['pharmacyName'] as String,
    pharmacyAddress: j['pharmacyAddress'] as String?,
    pharmacyPhone: j['pharmacyPhone'] as String?,
    customerName: j['customerName'] as String?,
    customerPhone: j['customerPhone'] as String?,
  );
}

class DeliveredJob {
  DeliveredJob({required this.id, required this.orderId, required this.pharmacyName, required this.deliveredAt, required this.tripKm});
  final String id, orderId, pharmacyName;
  final DateTime deliveredAt;
  final double tripKm;

  factory DeliveredJob.fromJson(Json j) => DeliveredJob(
    id: j['id'] as String,
    orderId: j['orderId'] as String,
    pharmacyName: j['pharmacyName'] as String,
    deliveredAt: DateTime.parse(j['deliveredAt'] as String),
    tripKm: _d(j['tripKm']),
  );
}

/// One line of what a rider earned: a delivery, or a failed trip they still made.
class EarningLine {
  EarningLine({required this.id, required this.at, required this.kind, required this.amountKobo, required this.orderId});
  final String id, kind, orderId;
  final DateTime at;
  final int amountKobo;

  bool get isDelivery => kind == 'delivery';

  factory EarningLine.fromJson(Json j) => EarningLine(
    id: j['id'] as String,
    at: DateTime.parse(j['at'] as String),
    kind: j['kind'] as String,
    amountKobo: (j['amountKobo'] as num).toInt(),
    orderId: j['orderId'] as String,
  );
}

class PayoutLine {
  PayoutLine({required this.id, required this.at, required this.amountKobo, required this.reference});
  final String id, reference;
  final DateTime at;
  final int amountKobo;

  factory PayoutLine.fromJson(Json j) => PayoutLine(
    id: j['id'] as String,
    at: DateTime.parse(j['at'] as String),
    amountKobo: (j['amountKobo'] as num).toInt(),
    reference: j['reference'] as String,
  );
}

/// What the rider is owed, what they have been paid, and where it came from (last 30 days).
class RiderEarnings {
  RiderEarnings({
    required this.balanceKobo,
    required this.earnedKobo,
    required this.paidKobo,
    required this.rangeEarnedKobo,
    required this.rangeDeliveries,
    required this.entries,
    required this.payouts,
  });
  final int balanceKobo, earnedKobo, paidKobo, rangeEarnedKobo, rangeDeliveries;
  final List<EarningLine> entries;
  final List<PayoutLine> payouts;

  factory RiderEarnings.fromJson(Json j) => RiderEarnings(
    balanceKobo: (j['balanceKobo'] as num).toInt(),
    earnedKobo: (j['earnedKobo'] as num).toInt(),
    paidKobo: (j['paidKobo'] as num).toInt(),
    rangeEarnedKobo: (j['rangeEarnedKobo'] as num).toInt(),
    rangeDeliveries: (j['rangeDeliveries'] as num).toInt(),
    entries: [for (final e in (j['entries'] as List)) EarningLine.fromJson(e as Json)],
    payouts: [for (final p in (j['payouts'] as List)) PayoutLine.fromJson(p as Json)],
  );
}
