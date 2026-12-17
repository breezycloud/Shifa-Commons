import 'dart:typed_data';

import 'package:file_picker/file_picker.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:intl/intl.dart';

import '../core/api/api_client.dart';
import '../core/api/models.dart';
import '../partner/partner_models.dart';
import 'lab_models.dart';

final myLabsProvider = FutureProvider.autoDispose<List<MyLab>>((ref) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/partner/labs/mine');
  return [for (final r in rows) MyLab.fromJson(r as Json)];
});

/// The lab a workspace route belongs to, or null if this account cannot work there.
final labProvider = FutureProvider.autoDispose.family<MyLab?, String>((ref, id) async {
  final all = await ref.watch(myLabsProvider.future);
  return all.where((l) => l.id == id && l.canWork).firstOrNull;
});

/// Paid bookings for one Abuja calendar day.
final labBookingsProvider = FutureProvider.autoDispose.family<List<LabQueueItem>, (String, DateTime)>((ref, key) async {
  final (labId, day) = key;
  final rows = await ref
      .read(apiClientProvider)
      .get<List<dynamic>>('/partner/labs/$labId/bookings', query: {'date': DateFormat('yyyy-MM-dd').format(day)});
  return [for (final r in rows) LabQueueItem.fromJson(r as Json)];
});

final labTestsProvider = FutureProvider.autoDispose.family<List<CatalogueTest>, String>((ref, labId) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/partner/labs/$labId/tests');
  return [for (final r in rows) CatalogueTest.fromJson(r as Json)];
});

final labStaffProvider = FutureProvider.autoDispose.family<List<StaffMember>, String>((ref, labId) async {
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/partner/labs/$labId/staff');
  return [for (final r in rows) StaffMember.fromJson(r as Json)];
});

/// A result document chosen for upload.
class PickedResult {
  PickedResult(this.name, this.bytes);
  final String name;
  final Uint8List bytes;
}

/// Opens the system file picker for a PDF or photo of a result. Replaced in tests.
final resultPickerProvider = Provider<Future<PickedResult?> Function()>((ref) {
  return () async {
    final file = await FilePicker.pickFile(type: FileType.custom, allowedExtensions: ['pdf', 'jpg', 'jpeg', 'png']);
    return file == null ? null : PickedResult(file.name, await file.readAsBytes());
  };
});
