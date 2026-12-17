import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'core/config.dart';
import 'core/push/push.dart';
import 'core/theme/theme.dart';
import 'doctor/doctor_router.dart';

/// Doctor app: same API, sign-in and design system, for taking consults and prescribing.
/// Run with `flutter run -t lib/main_doctor.dart`.
void main() => runApp(const ProviderScope(child: DoctorApp()));

class DoctorApp extends ConsumerWidget {
  const DoctorApp({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) => MaterialApp.router(
    title: '${AppConfig.brandName} for doctors',
    debugShowCheckedModeBanner: false,
    theme: buildTheme(Brightness.light),
    darkTheme: buildTheme(Brightness.dark),
    routerConfig: ref.watch(doctorRouterProvider),
    builder: (_, child) => PushBinding(router: ref.watch(doctorRouterProvider), routeFor: doctorPushRoute, child: child!),
    locale: const Locale('en', 'NG'),
    supportedLocales: const [Locale('en', 'NG'), Locale('en')],
    localizationsDelegates: GlobalMaterialLocalizations.delegates,
  );
}
