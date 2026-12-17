import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';

/// Small yes/no memories kept on this device only (e.g. "this rider has seen the first-run guide").
abstract class LocalFlags {
  Future<bool> get(String key);
  Future<void> set(String key, bool value);
}

class SecureLocalFlags implements LocalFlags {
  const SecureLocalFlags();
  static const _storage = FlutterSecureStorage();

  @override
  Future<bool> get(String key) async {
    try {
      return await _storage.read(key: 'flag.$key') == '1';
    } catch (_) {
      return false;
    }
  }

  @override
  Future<void> set(String key, bool value) async {
    try {
      await _storage.write(key: 'flag.$key', value: value ? '1' : '0');
    } catch (_) {
      // A device that cannot store it simply shows the guide again.
    }
  }
}

class MemoryLocalFlags implements LocalFlags {
  final _values = <String, bool>{};

  @override
  Future<bool> get(String key) async => _values[key] ?? false;

  @override
  Future<void> set(String key, bool value) async => _values[key] = value;
}

final localFlagsProvider = Provider<LocalFlags>((_) => const SecureLocalFlags());
