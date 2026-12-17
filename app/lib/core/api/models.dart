// DTOs mirroring the HealthMarket API (camelCase JSON). Money is integer kobo.

typedef Json = Map<String, dynamic>;

DateTime _date(Object? v) => DateTime.parse(v as String);
DateTime? _dateOrNull(Object? v) => v == null ? null : DateTime.parse(v as String);
int _int(Object? v) => (v as num).toInt();
double _double(Object? v) => (v as num).toDouble();

class Me {
  Me({required this.id, this.phone, this.email, this.fullName, this.dateOfBirth, this.sex, required this.roles, this.onboarded = true});
  final String id;
  final String? phone, email, fullName;

  /// `yyyy-MM-dd`, as the API sends it.
  final String? dateOfBirth;

  /// `F`, `M` or `X`.
  final String? sex;
  final List<String> roles;

  /// False only for a patient who has just signed up and has not been through (or skipped) the welcome.
  final bool onboarded;

  factory Me.fromJson(Json j) => Me(
    id: j['id'] as String,
    phone: j['phone'] as String?,
    email: j['email'] as String?,
    fullName: j['fullName'] as String?,
    dateOfBirth: j['dateOfBirth'] as String?,
    sex: j['sex'] as String?,
    roles: [for (final r in j['roles'] as List) r as String],
    onboarded: j['onboarded'] as bool? ?? true,
  );
}

class Address {
  Address({
    required this.id,
    required this.label,
    required this.line1,
    this.landmark,
    this.area,
    required this.lat,
    required this.lng,
    required this.isDefault,
  });
  final String id, label, line1;
  final String? landmark, area;
  final double lat, lng;
  final bool isDefault;

  factory Address.fromJson(Json j) => Address(
    id: j['id'] as String,
    label: j['label'] as String,
    line1: j['line1'] as String,
    landmark: j['landmark'] as String?,
    area: j['area'] as String?,
    lat: _double(j['lat']),
    lng: _double(j['lng']),
    isDefault: j['isDefault'] as bool,
  );

  Json toDelivery() => {'line1': line1, 'landmark': landmark, 'lat': lat, 'lng': lng};
}

class SearchHit {
  SearchHit({
    required this.productId,
    required this.name,
    this.strength,
    this.packSize,
    required this.rxRequired,
    required this.minPriceKobo,
    required this.maxPriceKobo,
    required this.pharmacyCount,
    required this.nearestKm,
  });
  final String productId, name;
  final String? strength, packSize;
  final bool rxRequired;
  final int minPriceKobo, maxPriceKobo, pharmacyCount;
  final double nearestKm;

  factory SearchHit.fromJson(Json j) => SearchHit(
    productId: j['productId'] as String,
    name: j['name'] as String,
    strength: j['strength'] as String?,
    packSize: j['packSize'] as String?,
    rxRequired: j['rxRequired'] as bool,
    minPriceKobo: _int(j['minPriceKobo']),
    maxPriceKobo: _int(j['maxPriceKobo']),
    pharmacyCount: _int(j['pharmacyCount']),
    nearestKm: _double(j['nearestKm']),
  );
}

class Product {
  Product({
    required this.id,
    required this.genericName,
    this.brandName,
    this.strength,
    this.dosageForm,
    this.packSize,
    this.description,
    this.nafdacNo,
    required this.rxRequired,
    this.imageUrl,
    this.category,
  });
  final String id, genericName;
  final String? brandName, strength, dosageForm, packSize, description, nafdacNo, imageUrl, category;
  final bool rxRequired;

  String get displayName => [brandName ?? genericName, if (strength != null) strength].join(' ');

  factory Product.fromJson(Json j) => Product(
    id: j['id'] as String,
    genericName: j['genericName'] as String,
    brandName: j['brandName'] as String?,
    strength: j['strength'] as String?,
    dosageForm: j['dosageForm'] as String?,
    packSize: j['packSize'] as String?,
    description: j['description'] as String?,
    nafdacNo: j['nafdacNo'] as String?,
    rxRequired: j['rxRequired'] as bool,
    imageUrl: j['imageUrl'] as String?,
    category: j['category'] as String?,
  );
}

class Offer {
  Offer({
    required this.pharmacyId,
    required this.pharmacyName,
    this.area,
    required this.isOpen24h,
    required this.priceKobo,
    required this.stockQty,
    required this.distanceKm,
  });
  final String pharmacyId, pharmacyName;
  final String? area;
  final bool isOpen24h;
  final int priceKobo, stockQty;
  final double distanceKm;

  factory Offer.fromJson(Json j) => Offer(
    pharmacyId: j['pharmacyId'] as String,
    pharmacyName: j['pharmacyName'] as String,
    area: j['area'] as String?,
    isOpen24h: j['isOpen24h'] as bool,
    priceKobo: _int(j['priceKobo']),
    stockQty: _int(j['stockQty']),
    distanceKm: _double(j['distanceKm']),
  );
}

class PharmacyCard {
  PharmacyCard({required this.id, required this.name, this.area, required this.addressLine, required this.isOpen24h, required this.distanceKm});
  final String id, name, addressLine;
  final String? area;
  final bool isOpen24h;
  final double distanceKm;

  factory PharmacyCard.fromJson(Json j) => PharmacyCard(
    id: j['id'] as String,
    name: j['name'] as String,
    area: j['area'] as String?,
    addressLine: j['addressLine'] as String,
    isOpen24h: j['isOpen24h'] as bool,
    distanceKm: _double(j['distanceKm']),
  );
}

class OrderItem {
  OrderItem({required this.productId, required this.productName, required this.unitPriceKobo, required this.qty, required this.rxRequired});
  final String productId, productName;
  final int unitPriceKobo, qty;
  final bool rxRequired;

  factory OrderItem.fromJson(Json j) => OrderItem(
    productId: j['productId'] as String,
    productName: j['productName'] as String,
    unitPriceKobo: _int(j['unitPriceKobo']),
    qty: _int(j['qty']),
    rxRequired: j['rxRequired'] as bool,
  );
}

class OrderStep {
  OrderStep({this.fromStatus, required this.toStatus, this.note, required this.at});
  final String? fromStatus, note;
  final String toStatus;
  final DateTime at;

  factory OrderStep.fromJson(Json j) =>
      OrderStep(fromStatus: j['fromStatus'] as String?, toStatus: j['toStatus'] as String, note: j['note'] as String?, at: _date(j['at']));
}

class Order {
  Order({
    required this.id,
    this.forLabel,
    required this.pharmacyName,
    required this.status,
    required this.fulfilment,
    required this.subtotalKobo,
    required this.deliveryKobo,
    required this.serviceFeeKobo,
    required this.totalKobo,
    required this.handoverCode,
    required this.createdAt,
    required this.items,
    required this.history,
    required this.pharmacyId,
    this.prescriptionId,
    this.deliveryLine,
    this.awaitingReturn = false,
    this.retryRequested = false,
    this.replyBy,
  });

  /// Who it is for when booked or ordered for someone the patient cares for.
  final String? forLabel;

  /// After a failed delivery: the package is still on its way back to the pharmacy.
  final bool awaitingReturn;

  /// The customer asked to send it again; it goes out when the pharmacy has it back.
  final bool retryRequested;

  /// An unanswered failed delivery is cancelled (full refund) at this time.
  final DateTime? replyBy;
  final String id, pharmacyId, pharmacyName, status, fulfilment, handoverCode;
  final String? deliveryLine, prescriptionId;
  final int subtotalKobo, deliveryKobo, serviceFeeKobo, totalKobo;
  final DateTime createdAt;
  final List<OrderItem> items;
  final List<OrderStep> history;

  factory Order.fromJson(Json j) => Order(
    id: j['id'] as String,
    forLabel: j['forLabel'] as String?,
    pharmacyId: j['pharmacyId'] as String,
    pharmacyName: j['pharmacyName'] as String,
    prescriptionId: j['prescriptionId'] as String?,
    awaitingReturn: j['awaitingReturn'] as bool? ?? false,
    retryRequested: j['retryRequested'] as bool? ?? false,
    replyBy: _dateOrNull(j['replyBy']),
    status: j['status'] as String,
    fulfilment: j['fulfilment'] as String,
    deliveryLine: (j['deliveryAddress'] as Json?)?['line1'] as String?,
    subtotalKobo: _int(j['subtotalKobo']),
    deliveryKobo: _int(j['deliveryKobo']),
    serviceFeeKobo: _int(j['serviceFeeKobo']),
    totalKobo: _int(j['totalKobo']),
    handoverCode: j['handoverCode'] as String,
    createdAt: _date(j['createdAt']),
    items: [for (final i in j['items'] as List) OrderItem.fromJson(i as Json)],
    history: [for (final h in j['history'] as List) OrderStep.fromJson(h as Json)],
  );
}

class OrderSummary {
  OrderSummary({
    required this.id,
    required this.pharmacyName,
    required this.status,
    required this.totalKobo,
    required this.itemCount,
    required this.createdAt,
  });
  final String id, pharmacyName, status;
  final int totalKobo, itemCount;
  final DateTime createdAt;

  factory OrderSummary.fromJson(Json j) => OrderSummary(
    id: j['id'] as String,
    pharmacyName: j['pharmacyName'] as String,
    status: j['status'] as String,
    totalKobo: _int(j['totalKobo']),
    itemCount: _int(j['itemCount']),
    createdAt: _date(j['createdAt']),
  );
}

class PaymentStarted {
  PaymentStarted({
    required this.reference,
    required this.authorizationUrl,
    required this.amountKobo,
    this.status = 'initialized',
    this.subsidyKobo = 0,
    this.totalKobo = 0,
  });
  final String reference, authorizationUrl, status;
  final int amountKobo, subsidyKobo, totalKobo;

  bool get isProgramSettled => status == 'succeeded' || authorizationUrl.startsWith('program://');

  factory PaymentStarted.fromJson(Json j) => PaymentStarted(
    reference: j['reference'] as String,
    authorizationUrl: j['authorizationUrl'] as String,
    amountKobo: _int(j['amountKobo']),
    status: j['status'] as String? ?? 'initialized',
    subsidyKobo: j['subsidyKobo'] == null ? 0 : _int(j['subsidyKobo']),
    totalKobo: j['totalKobo'] == null ? _int(j['amountKobo']) : _int(j['totalKobo']),
  );
}

class Prescription {
  Prescription({
    required this.id,
    required this.status,
    required this.source,
    this.prescriberName,
    this.validUntil,
    this.reviewReason,
    required this.refillsAllowed,
    required this.refillsUsed,
    required this.createdAt,
    this.forLabel,
  });
  final String id, status, source;
  final String? prescriberName, reviewReason, forLabel;
  final DateTime? validUntil;
  final int refillsAllowed, refillsUsed;
  final DateTime createdAt;

  bool get usable => status == 'approved' && (validUntil == null || !validUntil!.isBefore(DateTime.now())) && refillsUsed <= refillsAllowed;

  factory Prescription.fromJson(Json j) => Prescription(
    id: j['id'] as String,
    status: j['status'] as String,
    source: j['source'] as String,
    prescriberName: j['prescriberName'] as String?,
    validUntil: _dateOrNull(j['validUntil']),
    reviewReason: j['reviewReason'] as String?,
    refillsAllowed: _int(j['refillsAllowed']),
    refillsUsed: _int(j['refillsUsed']),
    createdAt: _date(j['createdAt']),
    forLabel: j['forLabel'] as String?,
  );
}

class Citation {
  Citation({required this.index, required this.title, required this.source});
  final int index;
  final String title, source;
  factory Citation.fromJson(Json j) => Citation(index: _int(j['index']), title: j['title'] as String, source: j['source'] as String);
}

class AssistantReply {
  AssistantReply({this.messageId, required this.kind, required this.text, required this.citations, this.emergencyNumbers = const [], required this.offerDoctor});
  final int? messageId;
  final String kind, text;
  final List<Citation> citations;
  final List<String> emergencyNumbers;
  final bool offerDoctor;

  bool get isEmergency => kind == 'emergency';

  factory AssistantReply.fromJson(Json j) => AssistantReply(
    messageId: (j['messageId'] as num?)?.toInt(),
    kind: j['kind'] as String,
    text: j['text'] as String,
    citations: [for (final c in j['citations'] as List) Citation.fromJson(c as Json)],
    emergencyNumbers: [for (final n in ((j['emergency'] as Json?)?['numbers'] as List? ?? const [])) n as String],
    offerDoctor: j['offerDoctor'] as bool,
  );
}

class PaymentMethod {
  PaymentMethod({required this.id, required this.kind, required this.label});
  final String id, kind, label;

  factory PaymentMethod.fromJson(Json j) => PaymentMethod(id: j['id'] as String, kind: j['kind'] as String, label: j['label'] as String);
}

class RefillPlanItem {
  RefillPlanItem({required this.productId, required this.name, required this.qty});
  final String productId, name;
  final int qty;

  factory RefillPlanItem.fromJson(Json j) => RefillPlanItem(productId: j['productId'] as String, name: j['name'] as String, qty: _int(j['qty']));
}

/// A recurring refill. [nextRunOn] is a calendar date in Abuja time (no time of day).
class RefillPlan {
  RefillPlan({
    required this.id,
    required this.pharmacyId,
    required this.pharmacyName,
    this.prescriptionId,
    required this.items,
    required this.intervalDays,
    required this.nextRunOn,
    required this.status,
    this.holdReason,
    this.lastSubtotalKobo,
    required this.maxPriceIncreasePercent,
    required this.paymentMethodId,
    required this.deliveryLine,
  });
  final String id, pharmacyId, pharmacyName, status, paymentMethodId, deliveryLine;
  final String? prescriptionId, holdReason;
  final List<RefillPlanItem> items;
  final int intervalDays, maxPriceIncreasePercent;
  final int? lastSubtotalKobo;
  final DateTime nextRunOn;

  bool get onHold => status == 'active' && holdReason != null;
  bool get paused => status == 'paused';

  factory RefillPlan.fromJson(Json j) => RefillPlan(
    id: j['id'] as String,
    pharmacyId: j['pharmacyId'] as String,
    pharmacyName: j['pharmacyName'] as String,
    prescriptionId: j['prescriptionId'] as String?,
    items: [for (final i in j['items'] as List) RefillPlanItem.fromJson(i as Json)],
    intervalDays: _int(j['intervalDays']),
    nextRunOn: _date(j['nextRunOn']),
    status: j['status'] as String,
    holdReason: j['holdReason'] as String?,
    lastSubtotalKobo: j['lastSubtotalKobo'] == null ? null : _int(j['lastSubtotalKobo']),
    maxPriceIncreasePercent: _int(j['maxPriceIncreasePercent']),
    paymentMethodId: j['paymentAuthorizationId'] as String,
    deliveryLine: j['deliveryLine'] as String,
  );
}

class RefillRun {
  RefillRun({required this.runOn, required this.status, required this.attempts, this.orderId, this.lastError});
  final DateTime runOn;
  final String status;
  final int attempts;
  final String? orderId, lastError;

  factory RefillRun.fromJson(Json j) => RefillRun(
    runOn: _date(j['runOn']),
    status: j['status'] as String,
    attempts: _int(j['attempts']),
    orderId: j['orderId'] as String?,
    lastError: j['lastError'] as String?,
  );
}

/// Delivery job for an order. Rider position is only present while a rider carries it.
class Tracking {
  Tracking({
    required this.status,
    required this.pickupLat,
    required this.pickupLng,
    required this.dropoffLat,
    required this.dropoffLng,
    this.riderLat,
    this.riderLng,
    this.riderSeenAt,
    this.pickedUpAt,
    this.deliveredAt,
  });
  final String status;
  final double pickupLat, pickupLng, dropoffLat, dropoffLng;
  final double? riderLat, riderLng;
  final DateTime? riderSeenAt, pickedUpAt, deliveredAt;

  bool get hasRider => riderLat != null && riderLng != null;

  Tracking withRider(double lat, double lng, DateTime at) => Tracking(
    status: status,
    pickupLat: pickupLat,
    pickupLng: pickupLng,
    dropoffLat: dropoffLat,
    dropoffLng: dropoffLng,
    riderLat: lat,
    riderLng: lng,
    riderSeenAt: at,
    pickedUpAt: pickedUpAt,
    deliveredAt: deliveredAt,
  );

  factory Tracking.fromJson(Json j) => Tracking(
    status: j['status'] as String,
    pickupLat: _double(j['pickupLat']),
    pickupLng: _double(j['pickupLng']),
    dropoffLat: _double(j['dropoffLat']),
    dropoffLng: _double(j['dropoffLng']),
    riderLat: j['riderLat'] == null ? null : _double(j['riderLat']),
    riderLng: j['riderLng'] == null ? null : _double(j['riderLng']),
    riderSeenAt: _dateOrNull(j['riderSeenAt']),
    pickedUpAt: _dateOrNull(j['pickedUpAt']),
    deliveredAt: _dateOrNull(j['deliveredAt']),
  );
}

/// A rider position pushed over the tracking hub.
class RiderFix {
  RiderFix({required this.orderId, required this.lat, required this.lng, required this.at});
  final String orderId;
  final double lat, lng;
  final DateTime at;

  factory RiderFix.fromJson(Json j) => RiderFix(orderId: j['orderId'] as String, lat: _double(j['lat']), lng: _double(j['lng']), at: _date(j['at']));
}

class Doctor {
  Doctor({
    required this.id,
    required this.fullName,
    required this.specialty,
    required this.mdcnFolio,
    required this.verified,
    this.facility,
    required this.languages,
    required this.feeKobo,
    required this.rating,
    required this.modes,
  });
  final String id, fullName, specialty, mdcnFolio;
  final bool verified;
  final String? facility;
  final List<String> languages, modes;
  final int feeKobo;
  final double rating;

  factory Doctor.fromJson(Json j) => Doctor(
    id: j['id'] as String,
    fullName: j['fullName'] as String,
    specialty: j['specialty'] as String,
    mdcnFolio: j['mdcnFolio'] as String,
    verified: j['verified'] as bool,
    facility: j['facility'] as String?,
    languages: [for (final l in j['languages'] as List) l as String],
    feeKobo: _int(j['feeKobo']),
    rating: _double(j['rating']),
    modes: [for (final m in j['modes'] as List) m as String],
  );
}

class Slot {
  Slot({required this.startsAt, required this.endsAt});
  final DateTime startsAt, endsAt;

  factory Slot.fromJson(Json j) => Slot(startsAt: _date(j['startsAt']), endsAt: _date(j['endsAt']));
}

class Consult {
  Consult({
    required this.id,
    this.forLabel,
    required this.doctorId,
    required this.doctorName,
    required this.specialty,
    required this.startsAt,
    required this.endsAt,
    required this.mode,
    required this.status,
    required this.feeKobo,
    required this.joinOpensAt,
    this.reason,
    this.notes,
    this.expiresAt,
  });

  /// Who it is for when booked or ordered for someone the patient cares for.
  final String? forLabel;
  final String id, doctorId, doctorName, specialty, mode, status;
  final DateTime startsAt, endsAt, joinOpensAt;
  final int feeKobo;
  final String? reason, notes;
  final DateTime? expiresAt;

  bool get upcoming => status == 'pending_payment' || status == 'confirmed' || status == 'in_progress';

  factory Consult.fromJson(Json j) => Consult(
    id: j['id'] as String,
    forLabel: j['forLabel'] as String?,
    doctorId: j['doctorId'] as String,
    doctorName: j['doctorName'] as String,
    specialty: j['specialty'] as String,
    startsAt: _date(j['startsAt']),
    endsAt: _date(j['endsAt']),
    mode: j['mode'] as String,
    status: j['status'] as String,
    feeKobo: _int(j['feeKobo']),
    joinOpensAt: _date(j['joinOpensAt']),
    reason: j['reason'] as String?,
    notes: j['notes'] as String?,
    expiresAt: _dateOrNull(j['expiresAt']),
  );
}

class ChatMessage {
  ChatMessage({required this.id, required this.senderRole, required this.body, required this.createdAt});
  final int id;
  final String senderRole, body;
  final DateTime createdAt;

  factory ChatMessage.fromJson(Json j) =>
      ChatMessage(id: _int(j['id']), senderRole: j['senderRole'] as String, body: j['body'] as String, createdAt: _date(j['createdAt']));
}

class LabTest {
  LabTest({
    required this.id,
    required this.labId,
    required this.labName,
    required this.name,
    required this.sampleType,
    required this.fastingHours,
    required this.turnaroundHours,
    required this.priceKobo,
    required this.isPackage,
    required this.homeCollection,
  });
  final String id, labId, labName, name, sampleType;
  final int fastingHours, turnaroundHours, priceKobo;
  final bool isPackage, homeCollection;

  factory LabTest.fromJson(Json j) => LabTest(
    id: j['id'] as String,
    labId: j['labId'] as String,
    labName: j['labName'] as String,
    name: j['name'] as String,
    sampleType: j['sampleType'] as String,
    fastingHours: _int(j['fastingHours']),
    turnaroundHours: _int(j['turnaroundHours']),
    priceKobo: _int(j['priceKobo']),
    isPackage: j['isPackage'] as bool,
    homeCollection: j['homeCollection'] as bool,
  );
}

class LabBooking {
  LabBooking({
    required this.id,
    this.forLabel,
    required this.labId,
    required this.labName,
    required this.mode,
    required this.windowStart,
    required this.windowEnd,
    required this.status,
    required this.totalKobo,
    required this.tests,
    this.expiresAt,
  });

  /// Who it is for when booked or ordered for someone the patient cares for.
  final String? forLabel;
  final String id, labId, labName, mode, status, tests;
  final DateTime windowStart, windowEnd;
  final int totalKobo;
  final DateTime? expiresAt;

  factory LabBooking.fromJson(Json j) => LabBooking(
    id: j['id'] as String,
    forLabel: j['forLabel'] as String?,
    labId: j['labId'] as String,
    labName: j['labName'] as String,
    mode: j['mode'] as String,
    windowStart: _date(j['windowStart']),
    windowEnd: _date(j['windowEnd']),
    status: j['status'] as String,
    totalKobo: _int(j['totalKobo']),
    tests: j['tests'] as String,
    expiresAt: _dateOrNull(j['expiresAt']),
  );
}

class LabResult {
  LabResult({required this.id, required this.contentType, required this.releasedAt});
  final String id, contentType;
  final DateTime releasedAt;

  bool get isImage => contentType.startsWith('image/');

  factory LabResult.fromJson(Json j) => LabResult(id: j['id'] as String, contentType: j['contentType'] as String, releasedAt: _date(j['releasedAt']));
}
