import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import 'core/auth/auth_controller.dart';
import 'core/push/push.dart';
import 'features/assistant/assistant_screen.dart';
import 'features/auth/sign_in_screen.dart';
import 'features/catalogue/product_screen.dart';
import 'features/catalogue/search_screen.dart';
import 'core/api/models.dart';
import 'core/session.dart';
import 'features/checkout/checkout_screen.dart';
import 'features/onboarding/welcome_screen.dart';
import 'features/consults/book_consult_screen.dart';
import 'features/consults/consult_chat_screen.dart';
import 'features/consults/consult_detail_screen.dart';
import 'features/consults/consults_screen.dart';
import 'features/consults/doctors_screen.dart';
import 'features/home/home_screen.dart';
import 'features/labs/lab_book_screen.dart';
import 'features/labs/lab_bookings_screen.dart';
import 'features/labs/lab_tests_screen.dart';
import 'features/orders/order_detail_screen.dart';
import 'features/orders/orders_screen.dart';
import 'features/prescriptions/prescriptions_screen.dart';
import 'features/profile/dependants_screen.dart';
import 'features/profile/edit_profile_screen.dart';
import 'features/profile/health_profile_screen.dart';
import 'features/profile/notification_settings_screen.dart';
import 'features/profile/privacy_screen.dart';
import 'features/profile/profile_screen.dart';
import 'features/refills/refill_setup_screen.dart';
import 'features/refills/refills_screen.dart';
import 'shell/app_shell.dart';

/// The screen a patient notification opens (types sent by the API's Notifications module).
String? patientPushRoute(Map<String, String> data) {
  final id = pushId(data);
  return switch (data['type']) {
    'order' when id != null => '/orders/$id',
    'prescription' => '/prescriptions',
    'refill_plan' => '/refills',
    'consult' when id != null => '/consults/$id',
    'consult_chat' when id != null => '/consults/$id/chat',
    'lab_booking' when id != null => '/lab-bookings/$id',
    _ => null,
  };
}

/// Signed in: wait for the profile (so a new account never flashes Home), send a new account to the welcome once, and keep
/// everyone else out of it. A profile that fails to load never blocks the app.
String? _signedInRedirect(AsyncValue<Me> me, String at) {
  final waiting = me.isLoading && !me.hasValue;
  if (waiting) return at == '/loading' ? null : '/loading';
  final needsWelcome = me.hasValue && !me.requireValue.onboarded;
  if (needsWelcome) return at == '/welcome' ? null : '/welcome';
  return at == '/sign-in' || at == '/loading' || at == '/welcome' ? '/' : null;
}

final routerProvider = Provider<GoRouter>((ref) {
  // Bridge auth state into go_router so sign-in/out re-runs the redirect.
  final auth = ValueNotifier<AuthStatus>(ref.read(authProvider));
  ref.listen(authProvider, (_, next) => auth.value = next);
  ref.onDispose(auth.dispose);
  // A brand-new account is sent to the welcome once; this wakes the redirect when the profile loads or changes.
  final profile = ValueNotifier<int>(0);
  ref.listen(meProvider, (_, _) => profile.value++);
  ref.onDispose(profile.dispose);

  return GoRouter(
    initialLocation: '/',
    refreshListenable: Listenable.merge([auth, profile]),
    debugLogDiagnostics: kDebugMode,
    redirect: (context, state) {
      final atSignIn = state.matchedLocation == '/sign-in';
      return switch (auth.value) {
        AuthStatus.unknown => state.matchedLocation == '/loading' ? null : '/loading',
        AuthStatus.signedOut => atSignIn ? null : '/sign-in',
        AuthStatus.signedIn => _signedInRedirect(ref.read(meProvider), state.matchedLocation),
      };
    },
    routes: [
      GoRoute(
        path: '/loading',
        builder: (_, _) => const Scaffold(body: Center(child: CircularProgressIndicator())),
      ),
      GoRoute(path: '/sign-in', builder: (_, _) => const SignInScreen()),
      GoRoute(path: '/welcome', builder: (_, _) => const WelcomeScreen()),
      StatefulShellRoute.indexedStack(
        builder: (_, _, shell) => AppShell(shell: shell),
        branches: [
          StatefulShellBranch(
            routes: [GoRoute(path: '/', builder: (_, _) => const HomeScreen())],
          ),
          StatefulShellBranch(
            routes: [
              GoRoute(
                path: '/orders',
                builder: (_, _) => const OrdersScreen(),
                routes: [
                  GoRoute(
                    path: ':id',
                    builder: (_, s) => OrderDetailScreen(orderId: s.pathParameters['id']!),
                  ),
                ],
              ),
            ],
          ),
          StatefulShellBranch(
            routes: [GoRoute(path: '/assistant', builder: (_, _) => const AssistantScreen())],
          ),
          StatefulShellBranch(
            routes: [GoRoute(path: '/profile', builder: (_, _) => const ProfileScreen())],
          ),
        ],
      ),
      GoRoute(
        path: '/search',
        builder: (_, s) => SearchScreen(initialQuery: s.uri.queryParameters['q'] ?? ''),
      ),
      GoRoute(
        path: '/product/:id',
        builder: (_, s) => ProductScreen(productId: s.pathParameters['id']!),
      ),
      GoRoute(
        path: '/checkout',
        redirect: (_, s) => s.extra is CheckoutArgs ? null : '/', // not deep-linkable: needs a chosen offer
        builder: (_, s) => CheckoutScreen(args: s.extra! as CheckoutArgs),
      ),
      GoRoute(path: '/profile/edit', builder: (_, _) => const EditProfileScreen()),
      GoRoute(path: '/profile/health', builder: (_, _) => const HealthProfileScreen()),
      GoRoute(path: '/profile/people', builder: (_, _) => const DependantsScreen()),
      GoRoute(path: '/profile/privacy', builder: (_, _) => const PrivacyScreen()),
      GoRoute(path: '/profile/notifications', builder: (_, _) => const NotificationSettingsScreen()),
      GoRoute(path: '/prescriptions', builder: (_, _) => const PrescriptionsScreen()),
      GoRoute(path: '/refills', builder: (_, _) => const RefillsScreen()),
      GoRoute(path: '/doctors', builder: (_, _) => const DoctorsScreen()),
      GoRoute(
        path: '/doctors/book',
        redirect: (_, s) => s.extra is Doctor ? null : '/doctors', // needs the chosen doctor
        builder: (_, s) => BookConsultScreen(doctor: s.extra! as Doctor),
      ),
      GoRoute(
        path: '/consults',
        builder: (_, _) => const ConsultsScreen(),
        routes: [
          GoRoute(
            path: ':id',
            builder: (_, s) => ConsultDetailScreen(consultId: s.pathParameters['id']!),
            routes: [
              GoRoute(
                path: 'chat',
                builder: (_, s) => ConsultChatScreen(consultId: s.pathParameters['id']!),
              ),
            ],
          ),
        ],
      ),
      GoRoute(path: '/labs', builder: (_, _) => const LabTestsScreen()),
      GoRoute(
        path: '/labs/book',
        redirect: (_, s) => s.extra is List<LabTest> ? null : '/labs', // needs the chosen tests
        builder: (_, s) => LabBookScreen(tests: s.extra! as List<LabTest>),
      ),
      GoRoute(
        path: '/lab-bookings',
        builder: (_, _) => const LabBookingsScreen(),
        routes: [
          GoRoute(
            path: ':id',
            builder: (_, s) => LabBookingDetailScreen(bookingId: s.pathParameters['id']!),
          ),
        ],
      ),
      GoRoute(
        path: '/refills/new',
        redirect: (_, s) => s.extra is RefillSetupArgs ? null : '/refills', // needs an order or product to refill
        builder: (_, s) => RefillSetupScreen(args: s.extra! as RefillSetupArgs),
      ),
    ],
  );
});
