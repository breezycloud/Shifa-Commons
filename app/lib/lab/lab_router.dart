import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../core/auth/auth_controller.dart';
import '../features/auth/sign_in_screen.dart';
import 'lab_shell.dart';
import 'screens/apply_screen.dart';
import 'screens/bookings_screen.dart';
import '../partner/screens/earnings_screen.dart';
import 'screens/gate_screen.dart';
import 'screens/team_screen.dart';
import 'screens/tests_screen.dart';

final labRouterProvider = Provider<GoRouter>((ref) {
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
            const SignInScreen(headline: ('Your lab,', 'online'), footer: 'For licensed laboratories and their staff. Patients use the main app.'),
      ),
      GoRoute(path: '/', builder: (_, _) => const GateScreen()),
      GoRoute(path: '/apply', builder: (_, _) => const ApplyScreen()),
      ShellRoute(
        builder: (_, s, child) => LabShell(labId: s.pathParameters['lid']!, location: s.matchedLocation, child: child),
        routes: [
          GoRoute(
            path: '/l/:lid',
            redirect: (_, s) => s.matchedLocation == '/l/${s.pathParameters['lid']}' ? '/l/${s.pathParameters['lid']}/bookings' : null,
          ),
          GoRoute(
            path: '/l/:lid/bookings',
            builder: (_, s) => BookingsScreen(labId: s.pathParameters['lid']!),
          ),
          GoRoute(
            path: '/l/:lid/tests',
            builder: (_, s) => TestsScreen(labId: s.pathParameters['lid']!),
          ),
          GoRoute(
            path: '/l/:lid/earnings',
            builder: (_, s) => EarningsScreen(kind: 'lab', vendorId: s.pathParameters['lid']!),
          ),
          GoRoute(
            path: '/l/:lid/team',
            builder: (_, s) => TeamScreen(labId: s.pathParameters['lid']!),
          ),
        ],
      ),
    ],
  );
});
