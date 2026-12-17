import 'dart:convert';

import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';

/// Strict non-PHI read-through cache for public reference data (deployment config and OTC/public catalogue
/// snippets). Never stores prescriptions, health profiles, consultations, lab results, or chat transcripts.
abstract class PublicCache {
  Future<T?> readJson<T>(String key, T Function(Object? raw) parse);
  Future<void> writeJson(String key, Object value);
}

class StoragePublicCache implements PublicCache {
  StoragePublicCache([FlutterSecureStorage? storage])
      : _storage = storage ?? const FlutterSecureStorage();

  final FlutterSecureStorage _storage;
  final Map<String, String> _mem = {};

  static const _prefix = 'shifa_public_cache_';
  static const _allowedKeys = {'public_config', 'popular_products'};

  void _guard(String key) {
    if (!_allowedKeys.contains(key)) {
      throw ArgumentError.value(key, 'key', 'Only allowlisted non-PHI public keys may be cached.');
    }
  }

  @override
  Future<T?> readJson<T>(String key, T Function(Object? raw) parse) async {
    _guard(key);
    try {
      final raw = _mem[key] ?? await _storage.read(key: '$_prefix$key');
      if (raw == null || raw.isEmpty) return null;
      _mem[key] = raw;
      return parse(jsonDecode(raw));
    } on MissingPluginException {
      return null;
    } on PlatformException {
      return null;
    } catch (_) {
      return null;
    }
  }

  @override
  Future<void> writeJson(String key, Object value) async {
    _guard(key);
    final encoded = jsonEncode(value);
    _mem[key] = encoded;
    try {
      await _storage.write(key: '$_prefix$key', value: encoded);
    } on MissingPluginException {
      // Widget tests without secure storage plugin fall back to memory cleanly.
    } on PlatformException {
      // Ignore transient platform keystore errors for non-critical cache.
    }
  }
}

class MemoryPublicCache implements PublicCache {
  final Map<String, String> _store = {};

  @override
  Future<T?> readJson<T>(String key, T Function(Object? raw) parse) async {
    final raw = _store[key];
    return raw == null ? null : parse(jsonDecode(raw));
  }

  @override
  Future<void> writeJson(String key, Object value) async {
    _store[key] = jsonEncode(value);
  }
}

final publicCacheProvider = Provider<PublicCache>((_) => StoragePublicCache());
