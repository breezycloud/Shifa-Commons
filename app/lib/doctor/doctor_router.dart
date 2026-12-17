import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../core/auth/auth_controller.dart';
import '../features/auth/sign_in_screen.dart';
import 'doctor_shell.dart';
import 'screens/apply_screen.dart';
import 'screens/availability_screen.dart';
import 'screens/chat_screen.dart';
import 'screens/consult_screen.dart';
import 'screens/consults_screen.dart';
import 'screens/gate_screen.dart';
import '../partner/screens/earnings_screen.dart';
import 'screens/prescribe_screen.dart';

/// A booking or reminder notification opens the signed-in doctor's consult list (via the gate).
String? doctorPushRoute(Map<String, String> data) => data['type'] == 'partner_consult' ? '/' : null;

final doctorRouterProvider = Provider<GoRouter>((ref) {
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
        builder: (_, _) =>
            const SignInScreen(headline: ('Your consults,', 'in one place'), footer: 'For registered doctors. Patients use the main app.'),
      ),
      GoRoute(path: '/', builder: (_, _) => const GateScreen()),
      GoRoute(path: '/apply', builder: (_, _) => const ApplyScreen()),
      ShellRoute(
        builder: (_, s, child) => DoctorShell(doctorId: s.pathParameters['did']!, location: s.matchedLocation, child: child),
        routes: [
          GoRoute(
            path: '/d/:did',
            redirect: (_, s) => s.matchedLocation == '/d/${s.pathParameters['did']}' ? '/d/${s.pathParameters['did']}/consults' : null,
          ),
          GoRoute(
            path: '/d/:did/consults',
            builder: (_, s) => ConsultsScreen(doctorId: s.pathParameters['did']!),
            routes: [
              GoRoute(
                path: ':cid',
                builder: (_, s) => ConsultScreen(doctorId: s.pathParameters['did']!, consultId: s.pathParameters['cid']!),
                routes: [
                  GoRoute(
                    path: 'chat',
                    builder: (_, s) => DoctorChatScreen(doctorId: s.pathParameters['did']!, consultId: s.pathParameters['cid']!),
                  ),
                  GoRoute(
                    path: 'prescribe',
                    builder: (_, s) => PrescribeScreen(doctorId: s.pathParameters['did']!, consultId: s.pathParameters['cid']!),
                  ),
                ],
              ),
            ],
          ),
          GoRoute(
            path: '/d/:did/availability',
            builder: (_, s) => AvailabilityScreen(doctorId: s.pathParameters['did']!),
          ),
          GoRoute(
            path: '/d/:did/earnings',
            builder: (_, s) => EarningsScreen(kind: 'doctor', vendorId: s.pathParameters['did']!),
          ),
        ],
      ),
    ],
  );
});
