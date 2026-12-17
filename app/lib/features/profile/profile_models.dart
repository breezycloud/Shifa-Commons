import '../../core/api/models.dart';

/// What a patient chooses to share. The API keeps every change as history; these are the two
/// purposes with an effect today.
class ConsentPurpose {
  static const assistant = 'ai_profile_context';
  static const marketing = 'marketing';
  static const version = '1';
}

class HealthProfile {
  const HealthProfile({this.allergies, this.conditions, this.medications, this.bloodGroup, this.genotype});

  final String? allergies, conditions, medications, bloodGroup, genotype;

  static const bloodGroups = ['A+', 'A-', 'B+', 'B-', 'AB+', 'AB-', 'O+', 'O-'];
  static const genotypes = ['AA', 'AS', 'AC', 'SS', 'SC', 'CC'];

  factory HealthProfile.fromJson(Json j) => HealthProfile(
    allergies: j['allergies'] as String?,
    conditions: j['conditions'] as String?,
    medications: j['medications'] as String?,
    bloodGroup: j['bloodGroup'] as String?,
    genotype: j['genotype'] as String?,
  );

  Json toJson() => {
    'allergies': allergies,
    'conditions': conditions,
    'medications': medications,
    'bloodGroup': bloodGroup,
    'genotype': genotype,
    'updatedAt': null,
  };
}

class Dependant {
  const Dependant({required this.id, required this.fullName, required this.relationship, this.dateOfBirth, this.sex});

  final String id, fullName, relationship;
  final String? dateOfBirth, sex;

  factory Dependant.fromJson(Json j) => Dependant(
    id: j['id'] as String,
    fullName: j['fullName'] as String,
    relationship: j['relationship'] as String,
    dateOfBirth: j['dateOfBirth'] as String?,
    sex: j['sex'] as String?,
  );
}

/// `yyyy-MM-dd`, the way the API reads and writes dates of birth.
String isoDate(DateTime d) => '${d.year.toString().padLeft(4, '0')}-${d.month.toString().padLeft(2, '0')}-${d.day.toString().padLeft(2, '0')}';
