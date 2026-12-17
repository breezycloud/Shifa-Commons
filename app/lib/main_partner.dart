import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'core/config.dart';
import 'core/push/push.dart';
import 'core/theme/theme.dart';
import 'partner/partner_router.dart';

/// Pharmacy partner app: same API, sign-in and design system as the patient app, its own
/// navigation. Run with `flutter run -t lib/main_partner.dart`.
void main() => runApp(const ProviderScope(child: PartnerApp()));

class PartnerApp extends ConsumerWidget {
  const PartnerApp({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) => MaterialApp.router(
    title: '${AppConfig.brandName} for pharmacies',
    debugShowCheckedModeBanner: false,
    theme: buildTheme(Brightness.light),
    darkTheme: buildTheme(Brightness.dark),
    routerConfig: ref.watch(partnerRouterProvider),
    builder: (_, child) => PushBinding(router: ref.watch(partnerRouterProvider), routeFor: partnerPushRoute, child: child!),
    locale: const Locale('en', 'NG'),
    supportedLocales: const [Locale('en', 'NG'), Locale('en')],
    localizationsDelegates: GlobalMaterialLocalizations.delegates,
  );
}
