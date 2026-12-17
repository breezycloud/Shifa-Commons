import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../core/auth/auth_controller.dart';
import '../core/push/push.dart';
import '../features/auth/sign_in_screen.dart';
import 'screens/apply_screen.dart';
import 'screens/earnings_screen.dart';
import 'screens/gate_screen.dart';
import 'screens/orders_board.dart';
import 'screens/rx_queue_screen.dart';
import 'screens/rx_review_screen.dart';
import 'screens/staff_screen.dart';
import 'screens/stock_screen.dart';
import 'workspace_shell.dart';

/// New and returning orders open that pharmacy's order board.
String? partnerPushRoute(Map<String, String> data) {
  final pid = pushId(data, 'pharmacyId');
  return data['type'] == 'partner_order' && pid != null ? '/p/$pid/orders' : null;
}

final partnerRouterProvider = Provider<GoRouter>((ref) {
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
            const SignInScreen(headline: ('Your pharmacy,', 'online'), footer: 'For licensed pharmacies and their staff. Patients use the main app.'),
      ),
      GoRoute(path: '/', builder: (_, _) => const GateScreen()),
      GoRoute(path: '/apply', builder: (_, _) => const ApplyScreen()),
      ShellRoute(
        builder: (_, s, child) => WorkspaceShell(pharmacyId: s.pathParameters['pid']!, location: s.matchedLocation, child: child),
        routes: [
          GoRoute(
            path: '/p/:pid',
            redirect: (_, s) => s.matchedLocation == '/p/${s.pathParameters['pid']}' ? '/p/${s.pathParameters['pid']}/orders' : null,
          ),
          GoRoute(
            path: '/p/:pid/orders',
            builder: (_, s) => OrdersBoard(pharmacyId: s.pathParameters['pid']!),
          ),
          GoRoute(
            path: '/p/:pid/prescriptions',
            builder: (_, s) => RxQueueScreen(pharmacyId: s.pathParameters['pid']!),
            routes: [
              GoRoute(
                path: ':rxId',
                builder: (_, s) => RxReviewScreen(pharmacyId: s.pathParameters['pid']!, prescriptionId: s.pathParameters['rxId']!),
              ),
            ],
          ),
          GoRoute(
            path: '/p/:pid/stock',
            builder: (_, s) => StockScreen(pharmacyId: s.pathParameters['pid']!),
          ),
          GoRoute(
            path: '/p/:pid/earnings',
            builder: (_, s) => EarningsScreen(vendorId: s.pathParameters['pid']!),
          ),
          GoRoute(
            path: '/p/:pid/staff',
            builder: (_, s) => StaffScreen(pharmacyId: s.pathParameters['pid']!),
          ),
        ],
      ),
    ],
  );
});
