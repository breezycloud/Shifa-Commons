// DTOs for the pharmacy partner API (/partner/...). Money is integer kobo.
import '../core/api/models.dart';
import '../core/format.dart';

int _int(Object? v) => (v as num).toInt();

abstract final class PharmacyRoles {
  static const owner = 'pharmacy_owner';
  static const pharmacist = 'pharmacist';
  static const staff = 'pharmacy_staff';

  static String label(String role) => switch (role) {
    owner => 'Owner',
    pharmacist => 'Pharmacist',
    staff => 'Staff',
    _ => role,
  };
}

class MyPharmacy {
  MyPharmacy({
    required this.id,
    required this.name,
    this.area,
    required this.status,
    required this.isOpen24h,
    required this.isApplicant,
    required this.roles,
  });
  final String id, name, status;
  final String? area;
  final bool isOpen24h, isApplicant;
  final List<String> roles;

  bool get isOwner => roles.contains(PharmacyRoles.owner);

  /// Owners and pharmacists may approve prescriptions (licensed review).
  bool get canReviewRx => isOwner || roles.contains(PharmacyRoles.pharmacist);

  /// Can open the workspace with the current token.
  bool get canWork => status == 'active' && roles.isNotEmpty;

  factory MyPharmacy.fromJson(Json j) => MyPharmacy(
    id: j['id'] as String,
    name: j['name'] as String,
    area: j['area'] as String?,
    status: j['status'] as String,
    isOpen24h: j['isOpen24h'] as bool,
    isApplicant: j['isApplicant'] as bool,
    roles: [for (final r in j['roles'] as List) r as String],
  );
}

class PartnerOrderItem {
  PartnerOrderItem({required this.productName, required this.qty, required this.unitPriceKobo, required this.rxRequired});
  final String productName;
  final int qty, unitPriceKobo;
  final bool rxRequired;

  factory PartnerOrderItem.fromJson(Json j) => PartnerOrderItem(
    productName: j['productName'] as String,
    qty: _int(j['qty']),
    unitPriceKobo: _int(j['unitPriceKobo']),
    rxRequired: j['rxRequired'] as bool,
  );
}

class PartnerOrder {
  PartnerOrder({
    required this.id,
    required this.status,
    required this.fulfilment,
    required this.subtotalKobo,
    this.prescriptionId,
    required this.createdAt,
    required this.items,
    this.awaitingReturn = false,
    this.retryRequested = false,
    this.forLabel,
  });
  final String id, status, fulfilment;

  /// Who the medicine is for when the customer ordered for someone they care for.
  final String? forLabel;

  /// A failed delivery is on its way back; confirm it with "Received back".
  final bool awaitingReturn;

  /// The customer wants it sent again once it is back.
  final bool retryRequested;
  final int subtotalKobo;
  final String? prescriptionId;
  final DateTime createdAt;
  final List<PartnerOrderItem> items;

  /// What staff read out and write on the bag: the last 6 characters of the id.
  String get shortRef => orderRef(id);
  bool get needsRx => items.any((i) => i.rxRequired);

  factory PartnerOrder.fromJson(Json j) => PartnerOrder(
    id: j['id'] as String,
    status: j['status'] as String,
    fulfilment: j['fulfilment'] as String,
    subtotalKobo: _int(j['subtotalKobo']),
    prescriptionId: j['prescriptionId'] as String?,
    createdAt: DateTime.parse(j['createdAt'] as String),
    items: [for (final i in j['items'] as List) PartnerOrderItem.fromJson(i as Json)],
    awaitingReturn: j['awaitingReturn'] as bool? ?? false,
    retryRequested: j['retryRequested'] as bool? ?? false,
    forLabel: j['forLabel'] as String?,
  );
}

class RxQueueItem {
  RxQueueItem({required this.id, required this.status, this.patientNote, required this.createdAt, this.forLabel});
  final String id, status;
  final String? patientNote, forLabel;
  final DateTime createdAt;

  factory RxQueueItem.fromJson(Json j) => RxQueueItem(
    id: j['id'] as String,
    status: j['status'] as String,
    patientNote: j['patientNote'] as String?,
    createdAt: DateTime.parse(j['createdAt'] as String),
    forLabel: j['forLabel'] as String?,
  );
}

class Listing {
  Listing({
    required this.productId,
    required this.productName,
    required this.priceKobo,
    required this.stockQty,
    this.expiresOn,
    required this.updatedAt,
  });
  final String productId, productName;
  final int priceKobo, stockQty;
  final DateTime? expiresOn;
  final DateTime updatedAt;

  bool get outOfStock => stockQty == 0;
  bool get lowStock => stockQty > 0 && stockQty < 10;
  bool expiresWithin(Duration d) => expiresOn != null && expiresOn!.isBefore(DateTime.now().add(d));

  factory Listing.fromJson(Json j) => Listing(
    productId: j['productId'] as String,
    productName: j['productName'] as String,
    priceKobo: _int(j['priceKobo']),
    stockQty: _int(j['stockQty']),
    expiresOn: j['expiresOn'] == null ? null : DateTime.parse(j['expiresOn'] as String),
    updatedAt: DateTime.parse(j['updatedAt'] as String),
  );
}

class CatalogueItem {
  CatalogueItem({required this.productId, required this.name, this.packSize, required this.rxRequired, required this.listed});
  final String productId, name;
  final String? packSize;
  final bool rxRequired, listed;

  factory CatalogueItem.fromJson(Json j) => CatalogueItem(
    productId: j['productId'] as String,
    name: j['name'] as String,
    packSize: j['packSize'] as String?,
    rxRequired: j['rxRequired'] as bool,
    listed: j['listed'] as bool,
  );
}

class StatementLine {
  StatementLine({required this.at, required this.direction, required this.amountKobo, required this.memo});
  final DateTime at;
  final String direction, memo;
  final int amountKobo;

  /// Credits are money the platform owes the pharmacy; debits are refunds taken back.
  bool get isCredit => direction == 'C';

  factory StatementLine.fromJson(Json j) => StatementLine(
    at: DateTime.parse(j['at'] as String),
    direction: j['direction'] as String,
    amountKobo: _int(j['amountKobo']),
    memo: j['memo'] as String,
  );
}

class Statement {
  Statement({required this.creditsKobo, required this.debitsKobo, required this.netKobo, required this.lines});
  final int creditsKobo, debitsKobo, netKobo;
  final List<StatementLine> lines;

  factory Statement.fromJson(Json j) => Statement(
    creditsKobo: _int(j['creditsKobo']),
    debitsKobo: _int(j['debitsKobo']),
    netKobo: _int(j['netKobo']),
    lines: [for (final l in j['lines'] as List) StatementLine.fromJson(l as Json)],
  );
}

class StaffMember {
  StaffMember({required this.userId, this.phone, this.fullName, required this.role, required this.grantedAt});
  final String userId, role;
  final String? phone, fullName;
  final DateTime grantedAt;

  factory StaffMember.fromJson(Json j) => StaffMember(
    userId: j['userId'] as String,
    phone: j['phoneE164'] as String?,
    fullName: j['fullName'] as String?,
    role: j['role'] as String,
    grantedAt: DateTime.parse(j['grantedAt'] as String),
  );
}
