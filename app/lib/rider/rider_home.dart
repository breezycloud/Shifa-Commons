import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/api/api_error.dart';
import '../core/auth/auth_controller.dart';
import '../core/config.dart';
import '../core/onboarding/application_screen.dart';
import '../core/session.dart';
import '../core/theme/tokens.dart';
import '../core/widgets/kora_icons.dart';
import '../core/widgets/widgets.dart';
import '../core/widgets/workspace.dart';
import 'rider_onboarding.dart';
import 'rider_providers.dart';
import 'screens/bank_screen.dart';
import 'screens/earnings_screen.dart';
import 'screens/history_screen.dart';
import 'screens/jobs_screen.dart';

/// Checks the account is a registered rider, then shows Jobs and History.
class RiderHome extends ConsumerStatefulWidget {
  const RiderHome({super.key});

  @override
  ConsumerState<RiderHome> createState() => _RiderHomeState();
}

class _RiderHomeState extends ConsumerState<RiderHome> {
  int _tab = 0;
  bool _guideDone = false;

  Future<void> _signOut() async {
    // Stop sharing location before the session ends.
    if (ref.read(shiftProvider).online) await ref.read(shiftProvider.notifier).goOffline();
    await ref.read(authProvider.notifier).signOut();
  }

  @override
  Widget build(BuildContext context) {
    ref.listen(jobAlertProvider, (_, _) {
      ref.invalidate(offersProvider);
      setState(() => _tab = 0);
    });
    ref.listen(earningsAlertProvider, (_, _) {
      ref.invalidate(earningsProvider);
      setState(() => _tab = 2);
    });
    final profile = ref.watch(riderProfileProvider);
    final c = context.colors;
    Widget stateOnly(Widget body) => Scaffold(appBar: AppBar(title: const Text('${AppConfig.brandName} Rider')), body: body);
    return profile.when(
      loading: () => stateOnly(const LoadingView()),
      error: (e, _) => stateOnly(
        MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(riderProfileProvider),
        ),
      ),
      data: (p) {
        if (p == null || p.status != 'active') {
          return stateOnly(
            MessageView(
              icon: Icons.two_wheeler_outlined,
              title: p == null ? 'Not registered as a rider' : 'Your rider account is suspended',
              body: p == null
                  ? 'Riders are vetted and registered by our operations team. If you were registered recently, try again.'
                  : 'Contact operations to find out more.',
              actionLabel: 'Try again',
              onAction: () => ref.invalidate(riderProfileProvider),
            ),
          );
        }
        final seen = ref.watch(riderGuideSeenProvider).value;
        if (seen == null) return stateOnly(const LoadingView());
        if (!seen && !_guideDone) {
          return RiderGuide(
            onDone: () async {
              await markRiderGuideSeen(ref);
              if (mounted) setState(() => _guideDone = true);
            },
          );
        }
        final me = ref.watch(meProvider).value;
        final banner = _tab == 0
            ? riderDocumentsBanner(
                context,
                ref,
                () => Navigator.of(context).push(
                  MaterialPageRoute<void>(builder: (_) => const DocumentsScreen(basePath: '/rider/profile', title: 'Your documents', intro: 'Operations checks these before enabling your payouts. Photos or PDFs, up to 10 MB each.')),
                ),
              )
            : null;
        final bankBanner = _tab == 0 && banner == null
            ? riderBankBanner(context, ref, () => Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const BankScreen())))
            : null;
        return WorkspaceFrame(
          banner: banner ?? bankBanner,
          brandSvg: KoraIcons.bike,
          brandName: '${AppConfig.brandName} Rider',
          brandTone: c.primary,
          items: const [
            NavItem('Jobs', KoraIcons.bike),
            NavItem('History', KoraIcons.clock),
            NavItem('Earnings', KoraIcons.wallet),
          ],
          index: _tab,
          onSelect: (i) => setState(() => _tab = i),
          wideAt: 900,
          eyebrow: '${AppConfig.brandName} Rider',
          accountName: me?.fullName ?? me?.phone ?? 'Rider',
          accountRole: p.vehicle,
          menu: [MenuAction('Sign out', KoraIcons.logout, _signOut)],
          child: Center(
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 640),
              child: IndexedStack(index: _tab, children: [JobsScreen(profile: p), const HistoryScreen(), const EarningsScreen()]),
            ),
          ),
        );
      },
    );
  }
}
