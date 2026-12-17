import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../core/auth/auth_controller.dart';
import '../features/auth/sign_in_screen.dart';
import 'admin_shell.dart';
import 'screens/approvals_screen.dart';
import 'screens/disputes_screen.dart';
import 'screens/knowledge_base_screen.dart';
import 'screens/overview_screen.dart';
import 'screens/payments_screen.dart';
import 'screens/people_screen.dart';
import 'screens/riders_screen.dart';
import 'screens/rider_pay_screen.dart';
import 'screens/statements_screen.dart';
import 'screens/support_screen.dart';
import 'screens/integrations_screen.dart';
import 'screens/system_screen.dart';

final adminRouterProvider = Provider<GoRouter>((ref) {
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
            const SignInScreen(headline: ('Operations', 'console'), footer: 'For the operations and finance team only. Every action is recorded.'),
      ),
      ShellRoute(
        builder: (_, s, child) => AdminShell(location: s.uri.path, child: child),
        routes: [
          GoRoute(path: '/', builder: (_, _) => const OverviewScreen()),
          GoRoute(
            path: '/support',
            builder: (_, _) => const SupportScreen(),
            routes: [
              GoRoute(
                path: ':id',
                builder: (_, s) => AdminOrderScreen(orderId: s.pathParameters['id']!),
              ),
            ],
          ),
          GoRoute(
            path: '/approvals',
            builder: (_, s) => ApprovalsScreen(tab: s.uri.queryParameters['tab']),
          ),
          GoRoute(path: '/riders', builder: (_, _) => const RidersScreen()),
          GoRoute(path: '/disputes', builder: (_, _) => const DisputesScreen()),
          GoRoute(
            path: '/knowledge-base',
            builder: (_, s) => KnowledgeBaseScreen(tab: s.uri.queryParameters['tab']),
          ),
          GoRoute(
            path: '/payments',
            builder: (_, s) => PaymentsScreen(tab: s.uri.queryParameters['tab']),
          ),
          GoRoute(path: '/statements', builder: (_, _) => const StatementsScreen()),
          GoRoute(path: '/rider-pay', builder: (_, _) => const RiderPayScreen()),
          GoRoute(path: '/people', builder: (_, _) => const PeopleScreen()),
          GoRoute(path: '/integrations', builder: (_, _) => const IntegrationsScreen()),
          GoRoute(path: '/system', builder: (_, _) => const SystemScreen()),
        ],
      ),
    ],
  );
});
