import 'dart:typed_data';

import 'package:file_picker/file_picker.dart';
import 'package:flutter/foundation.dart' show kIsWeb;
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/models.dart';
import '../../core/auth/auth_controller.dart';
import 'profile_models.dart';

final healthProfileProvider = FutureProvider.autoDispose<HealthProfile>((ref) async {
  ref.watch(authProvider);
  return HealthProfile.fromJson(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/me/health-profile'));
});

final dependantsProvider = FutureProvider.autoDispose<List<Dependant>>((ref) async {
  ref.watch(authProvider);
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/me/dependants');
  return [for (final r in rows) Dependant.fromJson(r as Json)];
});

/// Where each consent stands now, by purpose. A purpose never answered is not granted.
final consentsProvider = FutureProvider.autoDispose<Map<String, bool>>((ref) async {
  ref.watch(authProvider);
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/me/consents');
  return {for (final r in rows) (r as Json)['purpose'] as String: r['granted'] as bool};
});

/// Saves the downloaded data to a place the person picks. A provider so tests need no file dialog.
/// Returns false when they cancelled.
final dataSaverProvider = Provider<Future<bool> Function(String fileName, Uint8List bytes)>(
  (ref) => (name, bytes) async {
    final saved = await FilePicker.saveFile(fileName: name, bytes: bytes, mimeType: 'application/json');
    return kIsWeb || saved != null; // the browser downloads without reporting where
  },
);
