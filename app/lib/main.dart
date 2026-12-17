import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'core/config.dart';
import 'core/push/push.dart';
import 'core/theme/theme.dart';
import 'router.dart';

void main() => runApp(const ProviderScope(child: HealthMarketApp()));

class HealthMarketApp extends ConsumerWidget {
  const HealthMarketApp({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) => MaterialApp.router(
    title: AppConfig.brandName,
    debugShowCheckedModeBanner: false,
    theme: buildTheme(Brightness.light),
    darkTheme: buildTheme(Brightness.dark),
    routerConfig: ref.watch(routerProvider),
    builder: (_, child) => PushBinding(router: ref.watch(routerProvider), routeFor: patientPushRoute, askAfterWelcome: true, child: child!),
    locale: const Locale('en', 'NG'),
    supportedLocales: const [Locale('en', 'NG'), Locale('en')],
    localizationsDelegates: GlobalMaterialLocalizations.delegates,
  );
}
