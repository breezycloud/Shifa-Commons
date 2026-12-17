import 'package:flutter_secure_storage/flutter_secure_storage.dart';

class Tokens {
  const Tokens(this.access, this.refresh);
  final String access;
  final String refresh;
}

/// Keychain (iOS) / EncryptedSharedPreferences-backed keystore (Android) / browser storage (web).
class TokenStore {
  TokenStore([FlutterSecureStorage? storage]) : _storage = storage ?? const FlutterSecureStorage();

  final FlutterSecureStorage _storage;
  Tokens? _cache;

  static const _accessKey = 'hm_access_token';
  static const _refreshKey = 'hm_refresh_token';

  Future<Tokens?> read() async {
    if (_cache != null) return _cache;
    final access = await _storage.read(key: _accessKey);
    final refresh = await _storage.read(key: _refreshKey);
    return _cache = access != null && refresh != null ? Tokens(access, refresh) : null;
  }

  Future<void> write(Tokens tokens) async {
    _cache = tokens;
    await _storage.write(key: _accessKey, value: tokens.access);
    await _storage.write(key: _refreshKey, value: tokens.refresh);
  }

  Future<void> clear() async {
    _cache = null;
    await _storage.delete(key: _accessKey);
    await _storage.delete(key: _refreshKey);
  }
}
