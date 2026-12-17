import 'package:dio/dio.dart';

/// The API answers errors as RFC 9457 problem details with a stable "code".
class ApiException implements Exception {
  ApiException({required this.status, required this.code, required this.message, this.fieldErrors = const {}});

  final int status;
  final String code;
  final String message;
  final Map<String, List<String>> fieldErrors;

  bool get isNetwork => status == 0;

  factory ApiException.from(Object error) {
    if (error is ApiException) return error;
    if (error is DioException) {
      final res = error.response;
      if (res == null) {
        return ApiException(status: 0, code: 'network', message: 'No connection. Check your internet and try again.');
      }
      final data = res.data;
      if (data is Map) {
        final errors = <String, List<String>>{};
        if (data['errors'] is Map) {
          (data['errors'] as Map).forEach((k, v) => errors['$k'] = [for (final m in (v as List)) '$m']);
        }
        final title = errors.isNotEmpty ? errors.values.first.first : (data['title'] as String? ?? 'Something went wrong.');
        return ApiException(
          status: res.statusCode ?? 0,
          code: data['code'] as String? ?? 'http_${res.statusCode}',
          message: title,
          fieldErrors: errors,
        );
      }
      if (res.statusCode == 429) return ApiException(status: 429, code: 'rate_limited', message: 'Too many attempts. Wait a minute and try again.');
      return ApiException(
        status: res.statusCode ?? 0,
        code: 'http_${res.statusCode}',
        message: 'Something went wrong on our side. Try again shortly.',
      );
    }
    return ApiException(status: -1, code: 'unexpected', message: 'Something went wrong. Try again.');
  }

  @override
  String toString() => message;
}
