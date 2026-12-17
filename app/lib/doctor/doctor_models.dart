import 'package:flutter/material.dart';

import '../core/api/models.dart';

/// A doctor profile the signed-in account owns or works for, with its approval state.
class MyDoctor {
  MyDoctor({
    required this.id,
    required this.fullName,
    required this.specialty,
    required this.status,
    required this.feeKobo,
    required this.mdcnVerified,
    required this.roles,
  });
  final String id, fullName, specialty, status;
  final int feeKobo;
  final bool mdcnVerified;
  final List<String> roles;

  /// Approved, and the access token already carries the doctor role.
  bool get canWork => status == 'active' && roles.contains('doctor');

  factory MyDoctor.fromJson(Json j) => MyDoctor(
    id: j['id'] as String,
    fullName: j['fullName'] as String,
    specialty: j['specialty'] as String,
    status: j['status'] as String,
    feeKobo: (j['feeKobo'] as num).toInt(),
    mdcnVerified: j['mdcnVerified'] as bool,
    roles: [for (final r in (j['roles'] as List)) '$r'],
  );
}

/// One weekly availability window, in Abuja time. Weekday 0 is Sunday (the API's convention).
class AvailabilityWindow {
  AvailabilityWindow({required this.weekday, required this.start, required this.end, required this.slotMinutes});
  int weekday;
  TimeOfDay start, end;
  int slotMinutes;

  static const weekdayNames = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
  static const slotChoices = [15, 20, 30, 45, 60];

  AvailabilityWindow copy() => AvailabilityWindow(weekday: weekday, start: start, end: end, slotMinutes: slotMinutes);

  int get startMinutes => start.hour * 60 + start.minute;
  int get endMinutes => end.hour * 60 + end.minute;

  static String _hms(TimeOfDay t) => '${t.hour.toString().padLeft(2, '0')}:${t.minute.toString().padLeft(2, '0')}:00';
  static TimeOfDay _parse(String v) => TimeOfDay(hour: int.parse(v.substring(0, 2)), minute: int.parse(v.substring(3, 5)));

  factory AvailabilityWindow.fromJson(Json j) => AvailabilityWindow(
    weekday: (j['weekday'] as num).toInt(),
    start: _parse(j['startTime'] as String),
    end: _parse(j['endTime'] as String),
    slotMinutes: (j['slotMinutes'] as num).toInt(),
  );

  Map<String, Object?> toJson() => {'weekday': weekday, 'startTime': _hms(start), 'endTime': _hms(end), 'slotMinutes': slotMinutes};

  /// What is wrong with this window on its own, or null.
  String? get problem {
    if (endMinutes <= startMinutes) return 'The end must be after the start.';
    if (endMinutes - startMinutes < slotMinutes) return 'The window is shorter than one slot.';
    return null;
  }
}

/// A booked consult as the doctor sees it.
class DoctorConsult {
  DoctorConsult({
    required this.id,
    required this.patientName,
    required this.startsAt,
    required this.endsAt,
    required this.mode,
    required this.status,
    this.reason,
    this.notes,
    this.forLabel,
  });
  final String id, mode, status;
  final String? patientName, reason, notes;

  /// Who the consult is for when the patient booked for a child or parent: "Chidi Okonkwo, child, 8 yrs".
  final String? forLabel;
  final DateTime startsAt, endsAt;

  String get patient => (patientName == null || patientName!.trim().isEmpty) ? 'Patient' : patientName!;

  factory DoctorConsult.fromJson(Json j) => DoctorConsult(
    id: j['id'] as String,
    patientName: j['patientName'] as String?,
    startsAt: DateTime.parse(j['startsAt'] as String),
    endsAt: DateTime.parse(j['endsAt'] as String),
    mode: j['mode'] as String,
    status: j['status'] as String,
    reason: j['reason'] as String?,
    notes: j['notes'] as String?,
    forLabel: j['forLabel'] as String?,
  );
}
