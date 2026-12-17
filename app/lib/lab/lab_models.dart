import '../core/api/models.dart';

/// A lab the signed-in account owns, works for, or applied to list.
class MyLab {
  MyLab({required this.id, required this.name, required this.status, required this.homeCollection, required this.isOwner, required this.roles});
  final String id, name, status;
  final bool homeCollection, isOwner;
  final List<String> roles;

  /// Approved, and the access token already carries the lab role.
  bool get canWork => status == 'active' && roles.contains('lab_staff');

  factory MyLab.fromJson(Json j) => MyLab(
    id: j['id'] as String,
    name: j['name'] as String,
    status: j['status'] as String,
    homeCollection: j['homeCollection'] as bool,
    isOwner: j['isOwner'] as bool,
    roles: [for (final r in (j['roles'] as List)) '$r'],
  );
}

/// A test or package in the lab's own catalogue (including ones switched off).
class CatalogueTest {
  CatalogueTest({
    required this.id,
    required this.name,
    required this.sampleType,
    required this.fastingHours,
    required this.turnaroundHours,
    required this.priceKobo,
    required this.isPackage,
    required this.isActive,
  });
  final String id, name, sampleType;
  final int fastingHours, turnaroundHours, priceKobo;
  final bool isPackage, isActive;

  factory CatalogueTest.fromJson(Json j) => CatalogueTest(
    id: j['id'] as String,
    name: j['name'] as String,
    sampleType: j['sampleType'] as String,
    fastingHours: (j['fastingHours'] as num).toInt(),
    turnaroundHours: (j['turnaroundHours'] as num).toInt(),
    priceKobo: (j['priceKobo'] as num).toInt(),
    isPackage: j['isPackage'] as bool,
    isActive: j['isActive'] as bool,
  );
}

/// A paid booking in the day's queue.
class LabQueueItem {
  LabQueueItem({
    required this.id,
    required this.mode,
    required this.windowStart,
    required this.windowEnd,
    required this.status,
    required this.tests,
    this.patientName,
    this.patientPhone,
    this.address,
    this.phlebotomistUserId,
    this.forLabel,
  });
  final String id, mode, status, tests;
  final String? patientName, patientPhone, address, phlebotomistUserId;

  /// Whose sample it is when the patient booked for someone they care for.
  final String? forLabel;
  final DateTime windowStart, windowEnd;

  bool get isHome => mode == 'home';
  String get patient => (patientName == null || patientName!.trim().isEmpty) ? 'Patient' : patientName!;

  factory LabQueueItem.fromJson(Json j) => LabQueueItem(
    id: j['id'] as String,
    mode: j['mode'] as String,
    windowStart: DateTime.parse(j['windowStart'] as String),
    windowEnd: DateTime.parse(j['windowEnd'] as String),
    status: j['status'] as String,
    tests: j['tests'] as String,
    patientName: j['patientName'] as String?,
    patientPhone: j['patientPhone'] as String?,
    forLabel: j['forLabel'] as String?,
    address: j['address'] as String?,
    phlebotomistUserId: j['phlebotomistUserId'] as String?,
  );
}
