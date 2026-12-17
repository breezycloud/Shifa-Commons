import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../core/auth/auth_controller.dart';
import '../core/config.dart';
import '../features/auth/sign_in_screen.dart';
import 'rider_home.dart';

/// A job alert opens the jobs list (offers are re-read, not deep-linked: another rider may have taken it).
String? riderPushRoute(Map<String, String> data) => const {'rider_job', 'rider_earnings'}.contains(data['type']) ? '/' : null;

final riderRouterProvider = Provider<GoRouter>((ref) {
  final auth = ValueNotifier<AuthStatus>(ref.read(authProvider));
  ref.listen(authProvider, (_, next) => auth.value = next);
  ref.onDispose(auth.dispose);

  return GoRouter(
    initialLocation: '/',
    refreshListenable: auth,
    debugLogDiagnostics: kDebugMode,
    redirect: (context, state) {
      final atSignIn = state.matchedLocation == '/sign-in';
      return switch (auth.value) {
        AuthStatus.unknown => state.matchedLocation == '/loading' ? null : '/loading',
        AuthStatus.signedOut => atSignIn ? null : '/sign-in',
        AuthStatus.signedIn => atSignIn || state.matchedLocation == '/loading' ? '/' : null,
      };
    },
    routes: [
      GoRoute(
        path: '/loading',
        builder: (_, _) => const Scaffold(body: Center(child: CircularProgressIndicator())),
      ),
      GoRoute(
        path: '/sign-in',
        builder: (_, _) => const SignInScreen(
          headline: ('Deliver with', AppConfig.brandName),
          footer: 'For registered riders. Use the phone number operations registered for you.',
        ),
      ),
      GoRoute(path: '/', builder: (_, _) => const RiderHome()),
    ],
  );
});
