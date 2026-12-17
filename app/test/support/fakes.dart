import 'dart:convert';
import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:healthmarket/core/auth/token_store.dart';

/// Token store that never touches platform secure storage.
class MemoryTokenStore extends TokenStore {
  MemoryTokenStore([this._tokens]);
  Tokens? _tokens;

  @override
  Future<Tokens?> read() async => _tokens;

  @override
  Future<void> write(Tokens tokens) async => _tokens = tokens;

  @override
  Future<void> clear() async => _tokens = null;
}

/// Answers API calls from a table of "METHOD /path" → (status, json). A [Uint8List] body is sent
/// as raw bytes (file downloads). Unknown routes return 404. Records each call and its request body.
class FakeApi implements HttpClientAdapter {
  FakeApi(this.routes);
  final Map<String, (int, Object?)> routes;
  final calls = <String>[];
  final bodies = <String, Object?>{};

  /// Called with "METHOD /path" for each request, before it is answered, so a test can change later answers (e.g. after an upload).
  void Function(String key)? onCall;

  @override
  Future<ResponseBody> fetch(RequestOptions options, Stream<Uint8List>? requestStream, Future<void>? cancelFuture) async {
    final key = '${options.method} ${options.uri.path.replaceFirst('/api/v1', '')}';
    calls.add(key);
    bodies[key] = options.data;
    onCall?.call(key);
    final (status, body) = routes[key] ?? (404, {'title': 'Not found', 'code': 'not_found', 'status': 404});
    if (body is Uint8List) return ResponseBody.fromBytes(body, status);
    return ResponseBody.fromString(
      jsonEncode(body),
      status,
      headers: {
        Headers.contentTypeHeader: ['application/json'],
      },
    );
  }

  @override
  void close({bool force = false}) {}
}
