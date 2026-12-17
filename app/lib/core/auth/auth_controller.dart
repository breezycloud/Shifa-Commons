import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../api/api_client.dart';
import '../push/push.dart';
import 'token_store.dart';

enum AuthStatus { unknown, signedOut, signedIn }

class OtpChallenge {
  OtpChallenge(this.challengeId, this.phone, this.resendAfter);
  final String challengeId;
  final String phone;
  final Duration resendAfter;
}

final authProvider = NotifierProvider<AuthController, AuthStatus>(AuthController.new);

class AuthController extends Notifier<AuthStatus> {
  @override
  AuthStatus build() {
    ref.listen(sessionExpiredProvider, (_, _) => state = AuthStatus.signedOut);
    _restore();
    return AuthStatus.unknown;
  }

  Future<void> _restore() async {
    final tokens = await ref.read(tokenStoreProvider).read();
    state = tokens == null ? AuthStatus.signedOut : AuthStatus.signedIn;
  }

  /// [phone] must already be E.164 (+234...). See [normaliseNigerianPhone].
  Future<OtpChallenge> requestCode(String phone) async {
    final res = await ref.read(apiClientProvider).post<Map<String, dynamic>>('/auth/otp/request', body: {'phone': phone});
    return OtpChallenge(res['challengeId'] as String, phone, Duration(seconds: (res['resendAfterSeconds'] as num).toInt()));
  }

  Future<void> verify(OtpChallenge challenge, String code) async {
    final res = await ref
        .read(apiClientProvider)
        .post<Map<String, dynamic>>('/auth/otp/verify', body: {'challengeId': challenge.challengeId, 'phone': challenge.phone, 'code': code});
    await ref.read(tokenStoreProvider).write(Tokens(res['accessToken'] as String, res['refreshToken'] as String));
    state = AuthStatus.signedIn;
  }

  Future<void> signOut() async {
    final store = ref.read(tokenStoreProvider);
    final tokens = await store.read();
    if (tokens != null) {
      await ref.read(pushRegistrationProvider).forget(); // while the session still works
      try {
        await ref.read(apiClientProvider).post<void>('/auth/logout', body: {'refreshToken': tokens.refresh});
      } catch (_) {
        // Signing out locally must always succeed, even offline.
      }
    }
    await store.clear();
    state = AuthStatus.signedOut;
  }
}

/// Accepts 0803..., 803..., 234803... or +234803... and returns +234XXXXXXXXXX, or null if not a Nigerian mobile.
String? normaliseNigerianPhone(String input) {
  final digits = input.replaceAll(RegExp(r'[^0-9]'), '');
  final local = switch (digits) {
    final d when d.startsWith('234') && d.length == 13 => d.substring(3),
    final d when d.startsWith('0') && d.length == 11 => d.substring(1),
    final d when d.length == 10 => d,
    _ => null,
  };
  if (local == null || !RegExp(r'^[789][01]\d{8}$').hasMatch(local)) return null;
  return '+234$local';
}
