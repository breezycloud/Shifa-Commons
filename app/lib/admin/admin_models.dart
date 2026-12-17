// DTOs for the operations console (/admin/...). Money is integer kobo.
import '../core/api/models.dart';

int _i(Object? v) => (v as num).toInt();
int? _io(Object? v) => v == null ? null : (v as num).toInt();
DateTime _d(Object? v) => DateTime.parse(v as String);
DateTime? _do(Object? v) => v == null ? null : DateTime.parse(v as String);

abstract final class StaffRoles {
  static const admin = 'admin';
  static const finance = 'finance';
  static const clinicalReviewer = 'clinical_reviewer';
  static const grantable = [admin, finance, clinicalReviewer];

  static String label(String r) => switch (r) {
    admin => 'Admin',
    finance => 'Finance',
    clinicalReviewer => 'Clinical reviewer',
    _ => r,
  };
}

class TodayMetrics {
  TodayMetrics(this.j);
  final Json j;
  int n(String key) => _i(j[key]);
}

class PharmacyApplicant {
  PharmacyApplicant(this.j);
  final Json j;
  String get id => j['id'] as String;
  String get name => j['name'] as String;
  String get status => j['status'] as String;
  String get area => j['area'] as String;
  String get cac => j['cacNumber'] as String;
  String get pcnPremises => j['pcnPremisesLicence'] as String;
  String get superintendent => j['superintendentName'] as String;
  String get superintendentPcn => j['superintendentPcnNo'] as String;
  String get phone => j['phoneE164'] as String;
  String get address => j['addressLine'] as String;
  bool get open24h => j['isOpen24h'] as bool;
  double get lat => (j['lat'] as num).toDouble();
  double get lng => (j['lng'] as num).toDouble();
  String? get reviewReason => j['reviewReason'] as String?;
  PayoutLine? get payout => PayoutLine.parse(j['payoutSummary'] as String?);
  DateTime get createdAt => _d(j['createdAt']);
}

class DoctorApplicant {
  DoctorApplicant(this.j);
  final Json j;
  String get id => j['id'] as String;
  String get name => j['fullName'] as String;
  String get status => j['status'] as String;
  String get specialty => j['specialty'] as String;
  String get folio => j['mdcnFolio'] as String;
  String? get facility => j['facility'] as String?;
  List<String> get languages => [for (final l in j['languages'] as List) l as String];
  int get feeKobo => _i(j['feeKobo']);
  String? get bio => j['bio'] as String?;
  String? get phone => j['phoneE164'] as String?;
  String? get reviewReason => j['reviewReason'] as String?;
  PayoutLine? get payout => PayoutLine.parse(j['payoutSummary'] as String?);
  DateTime get createdAt => _d(j['createdAt']);
}

class LabApplicant {
  LabApplicant(this.j);
  final Json j;
  String get id => j['id'] as String;
  String get name => j['name'] as String;
  String get status => j['status'] as String;
  String get licence => j['mlscnLicence'] as String;
  String get address => j['addressLine'] as String;
  String? get phone => j['phoneE164'] as String?;
  String? get reviewReason => j['reviewReason'] as String?;
  PayoutLine? get payout => PayoutLine.parse(j['payoutSummary'] as String?);
  bool get homeCollection => j['homeCollection'] as bool;
  DateTime get createdAt => _d(j['createdAt']);
}

class RiderRow {
  RiderRow(this.j);
  final Json j;
  String get userId => j['userId'] as String;
  String? get name => j['fullName'] as String?;
  String? get phone => j['phoneE164'] as String?;
  String get vehicle => j['vehicle'] as String;
  String? get plate => j['plate'] as String?;
  bool get coldChain => j['coldChain'] as bool;
  String get status => j['status'] as String;
  bool get online => j['isOnline'] as bool;
  String? get bankName => j['bankName'] as String?;
  String? get accountLast4 => j['accountLast4'] as String?;
  String? get accountName => j['accountName'] as String?;
  bool? get bankNameMatches => j['bankNameMatches'] as bool?;
  DateTime? get lastSeenAt => _do(j['lastSeenAt']);
}

/// A rider's earnings, payouts and what is still owed to them.
class RiderBalance {
  RiderBalance(this.j);
  final Json j;
  String get userId => j['userId'] as String;
  String? get name => j['fullName'] as String?;
  String? get phone => j['phoneE164'] as String?;
  String get status => j['status'] as String;
  int get balanceKobo => _i(j['balanceKobo']);
  int get earnedKobo => _i(j['earnedKobo']);
  int get paidKobo => _i(j['paidKobo']);
  DateTime? get lastPayoutAt => _do(j['lastPayoutAt']);
}

class DisputeRow {
  DisputeRow(this.j);
  final Json j;
  String get orderId => j['orderId'] as String;
  String get pharmacyName => j['pharmacyName'] as String;
  int get totalKobo => _i(j['totalKobo']);
  String get reason => j['reason'] as String;
  DateTime get createdAt => _d(j['createdAt']);
}

class OrderHit {
  OrderHit(this.j);
  final Json j;
  String get id => j['id'] as String;
  String get reference => j['reference'] as String;
  String get status => j['status'] as String;
  String get fulfilment => j['fulfilment'] as String;
  int get totalKobo => _i(j['totalKobo']);
  DateTime get createdAt => _d(j['createdAt']);
  String get pharmacyName => j['pharmacyName'] as String;
  String? get customerName => j['customerName'] as String?;
  String? get customerPhone => j['customerPhone'] as String?;
}

/// GET /admin/orders/{id}: the whole order across modules.
class AdminOrder {
  AdminOrder(this.j);
  final Json j;
  Json get head => j['order'] as Json;
  List<Json> list(String key) => [for (final r in j[key] as List) r as Json];
  Json? get delivery => j['delivery'] as Json?;
  Json? get dispute => j['dispute'] as Json?;
  String get status => head['status'] as String;
}

class StaffUser {
  StaffUser(this.j);
  final Json j;
  String get id => j['id'] as String;
  String? get phone => j['phoneE164'] as String?;
  String? get email => j['email'] as String?;
  String? get name => j['fullName'] as String?;
  String get status => j['status'] as String;
  List<String> get roles => [for (final r in j['roles'] as List) r as String];
}

class RefundRow {
  RefundRow(this.j);
  final Json j;
  String get id => j['id'] as String;
  String get kind => j['payableKind'] as String;
  String get payableId => j['payableId'] as String;
  int get amountKobo => _i(j['amountKobo']);
  String get status => j['status'] as String;
  String get reason => j['reason'] as String;
  String? get lastError => j['lastError'] as String?;
  DateTime get createdAt => _d(j['createdAt']);
}

class ReconIssue {
  ReconIssue(this.j);
  final Json j;
  int get id => _i(j['id']);
  String get day => j['day'] as String;
  String get reference => j['reference'] as String;
  String get kind => j['kind'] as String;
  int? get ours => _io(j['ourAmount']);
  int? get gateway => _io(j['gatewayAmount']);
}

class FailedWebhook {
  FailedWebhook(this.j);
  final Json j;
  int get id => _i(j['id']);
  String get eventKey => j['eventKey'] as String;
  String? get error => j['error'] as String?;
  DateTime get receivedAt => _d(j['receivedAt']);
}

class FailedEvent {
  FailedEvent(this.j);
  final Json j;
  int get id => _i(j['id']);
  String get type => j['type'] as String;
  int get attempts => _i(j['attempts']);
  String? get lastError => j['lastError'] as String?;
  DateTime get createdAt => _d(j['createdAt']);
}

class VendorRef {
  VendorRef(this.j);
  final Json j;
  String get id => j['id'] as String;
  String get name => j['name'] as String;
  String get status => j['status'] as String;
}

/// The payout account a vendor entered, as the queues report it: "ok|bank|last4|account name" or "check|..." while the name waits for operations.
class PayoutLine {
  PayoutLine(this.held, this.bank, this.last4, this.accountName);
  final bool held;
  final String bank, last4, accountName;

  String get text => '$bank ••$last4 · $accountName${held ? ' · name differs, payments held' : ''}';

  static PayoutLine? parse(String? raw) {
    if (raw == null) return null;
    final p = raw.split('|');
    return p.length < 4 ? null : PayoutLine(p[0] == 'check', p[1], p[2], p.sublist(3).join('|'));
  }
}

/// Which payment provider takes new payments and pays out, which others the server has keys for, and what a switch leaves behind.
class PaymentProviderState {
  PaymentProviderState(this.j);
  final Json j;
  String get active => j['active'] as String;
  String get activeLabel => j['activeLabel'] as String;
  bool get canSwitch => j['canSwitch'] as bool;
  List<({String name, String label})> get configured => [
    for (final c in j['configured'] as List) (name: (c as Map)['name'] as String, label: c['label'] as String),
  ];
  DateTime? get changedAt => _do(j['changedAt']);
  int get openCheckouts => _i(j['openCheckouts']);
  int get refundsInProgress => _i(j['refundsInProgress']);
  int get vendorsToRelink => _i(j['vendorsToRelink']);
  List<ProviderKeys> get providers => [for (final p in (j['providers'] as List? ?? const [])) ProviderKeys(p as Map<String, dynamic>)];
}

/// One provider's API-key state, for the console. The keys themselves never come back: only where they live, the last four characters and the mode.
class ProviderKeys {
  ProviderKeys(this.j);
  final Json j;
  String get name => j['name'] as String;
  String get label => j['label'] as String;
  bool get configured => j['configured'] as bool;

  /// 'database' (saved in the console) or 'server' (the server's settings); null when there are no keys.
  String? get source => j['source'] as String?;
  String? get keyHint => j['keyHint'] as String?;

  /// 'test' or 'live'.
  String? get mode => j['mode'] as String?;
  bool get needsWebhookSecret => j['needsWebhookSecret'] as bool;
  bool get hasWebhookSecret => j['hasWebhookSecret'] as bool;
  String get webhookUrl => j['webhookUrl'] as String;
  DateTime? get keysChangedAt => _do(j['keysChangedAt']);
}

/// One outside service the admin sets up (texts, video, assistant). Secrets never come back: only where each value lives and a hint of the end.
class IntegrationInfo {
  IntegrationInfo(this.j);
  final Json j;
  String get id => j['id'] as String;
  String get label => j['label'] as String;
  String get description => j['description'] as String;
  bool get configured => j['configured'] as bool;
  DateTime? get changedAt => _do(j['changedAt']);
  List<IntegrationFieldInfo> get fields => [for (final f in j['fields'] as List) IntegrationFieldInfo(f as Map<String, dynamic>)];
  bool get hasSaved => fields.any((f) => f.source == 'database');
}

class IntegrationFieldInfo {
  IntegrationFieldInfo(this.j);
  final Json j;
  String get name => j['name'] as String;
  String get label => j['label'] as String;
  bool get secret => j['secret'] as bool;
  bool get required => j['required'] as bool;

  /// 'database' (saved in the console), 'server' (the server's settings), 'default' or null.
  String? get source => j['source'] as String?;
  String? get value => j['value'] as String?;
  String? get hint => j['hint'] as String?;
  String? get help => j['help'] as String?;
  List<String>? get choices => (j['choices'] as List?)?.cast<String>();

  /// What to show for the current value: the value itself, the end of a secret, or that it is not set.
  String get shown => secret ? (hint ?? 'Not set') : (value ?? 'Not set');
}

class KbDocumentRow {
  KbDocumentRow(this.j);
  final Json j;
  String get id => j['id'] as String;
  String get title => j['title'] as String;
  String get source => j['source'] as String;
  String get locale => j['locale'] as String;
  int get version => _i(j['version']);
  String get status => j['status'] as String;
  int get sections => _i(j['sections']);
  DateTime get createdAt => _d(j['createdAt']);
  DateTime? get approvedAt => _do(j['approvedAt']);
}

class SafetyReviewItem {
  SafetyReviewItem(this.j);
  final Json j;
  int get messageId => _i(j['messageId']);
  String get conversationId => j['conversationId'] as String;
  String get answer => j['answer'] as String;
  String? get redFlag => j['redFlag'] as String?;
  bool? get helpful => j['helpful'] as bool?;
  String? get comment => j['comment'] as String?;
  DateTime get createdAt => _d(j['createdAt']);
  bool get guardrailTriggered => j['guardrailTriggered'] as bool? ?? false;
  String? get engineProvider => j['engineProvider'] as String?;
}

class RedFlagRuleEntry {
  RedFlagRuleEntry(this.j);
  final Json j;
  String get id => j['id'] as String;
  String get category => j['category'] as String;
  String get language => j['language'] as String;
  String get reviewStatus => j['reviewStatus'] as String;
  String get pattern => j['pattern'] as String;
  String get advice => j['advice'] as String;
}

class RedFlagCatalogSummary {
  RedFlagCatalogSummary(this.j);
  final Json j;
  String get version => j['version'] as String;
  int get ruleCount => _i(j['ruleCount']);
  List<String> get languages => [for (final l in (j['languages'] as List? ?? const [])) l as String];
  List<String> get categories => [for (final c in (j['categories'] as List? ?? const [])) c as String];
  List<RedFlagRuleEntry> get rules => [for (final r in (j['rules'] as List? ?? const [])) RedFlagRuleEntry(r as Json)];
}

class ProgramVoucherRow {
  ProgramVoucherRow(this.j);
  final Json j;
  String get id => j['id'] as String;
  String get code => j['code'] as String;
  String get programName => j['programName'] as String;
  String get discountKind => j['discountKind'] as String;
  int get value => _i(j['value']);
  int? get maxUses => _io(j['maxUses']);
  int get usedCount => _i(j['usedCount']);
  DateTime? get expiresAt => _do(j['expiresAt']);
  bool get isActive => j['isActive'] as bool;
  DateTime get createdAt => _d(j['createdAt']);
}
