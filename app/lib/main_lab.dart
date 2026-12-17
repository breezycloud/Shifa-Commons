import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'core/config.dart';
import 'core/theme/theme.dart';
import 'lab/lab_router.dart';

/// Lab app: same API, sign-in and design system, for collecting samples and delivering results.
/// Run with `flutter run -t lib/main_lab.dart`.
void main() => runApp(const ProviderScope(child: LabApp()));

class LabApp extends ConsumerWidget {
  const LabApp({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) => MaterialApp.router(
    title: '${AppConfig.brandName} for labs',
    debugShowCheckedModeBanner: false,
    theme: buildTheme(Brightness.light),
    darkTheme: buildTheme(Brightness.dark),
    routerConfig: ref.watch(labRouterProvider),
    locale: const Locale('en', 'NG'),
    supportedLocales: const [Locale('en', 'NG'), Locale('en')],
    localizationsDelegates: GlobalMaterialLocalizations.delegates,
  );
}
