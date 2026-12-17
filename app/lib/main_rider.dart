import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'core/config.dart';
import 'core/push/push.dart';
import 'core/theme/theme.dart';
import 'rider/rider_providers.dart';
import 'rider/rider_router.dart';

/// Rider app: same API, sign-in and design system, built for one-handed use on a phone.
/// Run with `flutter run -t lib/main_rider.dart`.
void main() => runApp(const ProviderScope(child: RiderApp()));

class RiderApp extends ConsumerWidget {
  const RiderApp({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) => MaterialApp.router(
    title: '${AppConfig.brandName} Rider',
    debugShowCheckedModeBanner: false,
    theme: buildTheme(Brightness.light),
    darkTheme: buildTheme(Brightness.dark),
    routerConfig: ref.watch(riderRouterProvider),
    builder: (_, child) => PushBinding(
      router: ref.watch(riderRouterProvider),
      routeFor: riderPushRoute,
      onArrive: (ref, _) => ref.invalidate(offersProvider),
      onOpen: (ref, data) =>
          data['type'] == 'rider_earnings' ? ref.read(earningsAlertProvider.notifier).opened() : ref.read(jobAlertProvider.notifier).opened(),
      child: child!,
    ),
    locale: const Locale('en', 'NG'),
    supportedLocales: const [Locale('en', 'NG'), Locale('en')],
    localizationsDelegates: GlobalMaterialLocalizations.delegates,
  );
}
