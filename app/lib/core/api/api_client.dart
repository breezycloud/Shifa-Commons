import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:uuid/uuid.dart';

import '../auth/token_store.dart';
import '../config.dart';
import 'api_error.dart';

final tokenStoreProvider = Provider<TokenStore>((ref) => TokenStore());

/// Fired when the session can no longer be refreshed; the auth controller listens and signs out.
final sessionExpiredProvider = NotifierProvider<SessionExpired, int>(SessionExpired.new);

class SessionExpired extends Notifier<int> {
  @override
  int build() => 0;
  void fire() => state++;
}

final apiClientProvider = Provider<ApiClient>((ref) {
  final client = ApiClient(ref.read(tokenStoreProvider), onSessionExpired: () => ref.read(sessionExpiredProvider.notifier).fire());
  ref.onDispose(client.close);
  return client;
});

/// Thin wrapper over Dio for /api/v1. Errors always surface as [ApiException].
class ApiClient {
  ApiClient(this._tokens, {required void Function() onSessionExpired, Dio? dio})
    : _dio =
          dio ??
          Dio(
            BaseOptions(
              baseUrl: '${AppConfig.apiBaseUrl}/api/v1',
              connectTimeout: const Duration(seconds: 15),
              receiveTimeout: const Duration(seconds: 60),
            ),
          ) {
    _dio.interceptors.add(_AuthInterceptor(_tokens, _dio, onSessionExpired));
  }

  final Dio _dio;
  final TokenStore _tokens;
  static const _uuid = Uuid();

  /// A fresh key per user action; reuse it when retrying the same action so the server de-duplicates.
  static String newIdempotencyKey() => _uuid.v4();

  Future<T> get<T>(String path, {Map<String, Object?>? query}) => _run(() => _dio.get<T>(path, queryParameters: query));

  /// Raw file download (e.g. a lab result), authenticated like any other call.
  Future<Uint8List> bytes(String path) => _run(() => _dio.get<Uint8List>(path, options: Options(responseType: ResponseType.bytes)));

  Future<T> post<T>(String path, {Object? body, String? idempotencyKey}) => _run(
    () => _dio.post<T>(
      path,
      data: body ?? const <String, Object?>{},
      options: idempotencyKey == null ? null : Options(headers: {'Idempotency-Key': idempotencyKey}),
    ),
  );

  Future<T> put<T>(String path, {Object? body}) => _run(() => _dio.put<T>(path, data: body));

  Future<T> delete<T>(String path) => _run(() => _dio.delete<T>(path));

  Future<T> upload<T>(String path, FormData form) => _run(() => _dio.post<T>(path, data: form));

  Future<T> _run<T>(Future<Response<T>> Function() call) async {
    try {
      return (await call()).data as T;
    } catch (e) {
      throw ApiException.from(e);
    }
  }

  Future<Tokens?> currentTokens() => _tokens.read();

  /// Swaps the refresh token for new tokens now, so roles granted since sign-in (e.g. a pharmacy
  /// just approved) take effect without signing out.
  Future<void> refreshSession() async {
    final current = await _tokens.read();
    if (current == null) throw ApiException(status: 401, code: 'signed_out', message: 'Sign in again.');
    final res = await post<Map<String, dynamic>>('/auth/token/refresh', body: {'refreshToken': current.refresh});
    await _tokens.write(Tokens(res['accessToken'] as String, res['refreshToken'] as String));
  }

  void close() => _dio.close();
}

/// Adds the bearer token and, on 401, refreshes once (serialised: concurrent 401s share one refresh).
class _AuthInterceptor extends QueuedInterceptor {
  _AuthInterceptor(this._tokens, this._dio, this._onSessionExpired);

  final TokenStore _tokens;
  final Dio _dio;
  final void Function() _onSessionExpired;

  static const _noAuth = ['/auth/otp/request', '/auth/otp/verify', '/auth/token/refresh'];

  @override
  Future<void> onRequest(RequestOptions options, RequestInterceptorHandler handler) async {
    if (!_noAuth.contains(options.path)) {
      final t = await _tokens.read();
      if (t != null) options.headers['Authorization'] = 'Bearer ${t.access}';
    }
    handler.next(options);
  }

  @override
  Future<void> onError(DioException err, ErrorInterceptorHandler handler) async {
    final req = err.requestOptions;
    if (err.response?.statusCode != 401 || _noAuth.contains(req.path) || req.extra['retried'] == true) {
      return handler.next(err);
    }
    final current = await _tokens.read();
    if (current == null) return handler.next(err);

    // Another request may have refreshed while this one waited in the queue.
    final sentWith = (req.headers['Authorization'] as String?)?.replaceFirst('Bearer ', '');
    var tokens = current;
    if (sentWith == current.access) {
      try {
        final res = await Dio(
          BaseOptions(baseUrl: _dio.options.baseUrl),
        ).post<Map<String, dynamic>>('/auth/token/refresh', data: {'refreshToken': current.refresh});
        tokens = Tokens(res.data!['accessToken'] as String, res.data!['refreshToken'] as String);
        await _tokens.write(tokens);
      } on DioException {
        await _tokens.clear();
        _onSessionExpired();
        return handler.next(err);
      }
    }

    req.headers['Authorization'] = 'Bearer ${tokens.access}';
    req.extra['retried'] = true;
    try {
      handler.resolve(await _dio.fetch<dynamic>(req));
    } on DioException catch (e) {
      handler.next(e);
    }
  }
}
