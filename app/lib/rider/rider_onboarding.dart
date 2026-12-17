import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core/local_flags.dart';
import '../core/onboarding/documents.dart';
import '../core/theme/tokens.dart';
import '../core/widgets/kora_bar.dart';
import '../core/widgets/kora_icons.dart';
import '../core/widgets/widgets.dart';
import 'rider_bank.dart';

const _guideFlag = 'rider_guide_seen';
const _locationFlag = 'rider_location_explained';

/// Whether this device has already shown the rider the first-run guide.
final riderGuideSeenProvider = FutureProvider.autoDispose<bool>((ref) => ref.read(localFlagsProvider).get(_guideFlag));

/// Three short pages for a rider's first sign-in: how a job goes, why location is shared, how and when they are paid.
class RiderGuide extends ConsumerStatefulWidget {
  const RiderGuide({super.key, required this.onDone});
  final VoidCallback onDone;

  @override
  ConsumerState<RiderGuide> createState() => _RiderGuideState();
}

class _RiderGuideState extends ConsumerState<RiderGuide> {
  int _page = 0;

  static const _pages = [
    (
      svg: KoraIcons.bike,
      eyebrow: 'Welcome',
      title: 'How a delivery goes',
      points: [
        ('1', 'Go online', 'Jobs near you appear with what you will earn and how far you ride.'),
        ('2', 'Accept and collect', 'Ride to the pharmacy and confirm pickup in the app.'),
        ('3', 'Deliver with the code', 'The customer reads you a 4-digit code at the door. Enter it to complete the delivery.'),
      ],
    ),
    (
      svg: KoraIcons.pin,
      eyebrow: 'Your location',
      title: 'Shared only while you work',
      points: [
        ('•', 'Only when you are online', 'The moment you go offline, sharing stops. We never track you off shift.'),
        ('•', 'Even with the screen off', 'A notification stays visible on your phone while you are online, so customers can follow their delivery.'),
        ('•', 'You will be asked once', 'Your phone asks permission the first time you go online. Choose "While using the app" or "Always".'),
      ],
    ),
    (
      svg: KoraIcons.wallet,
      eyebrow: 'Getting paid',
      title: 'Your earnings, in the open',
      points: [
        ('•', 'You see the fee first', 'Every job shows what you earn before you accept it.'),
        ('•', 'Earnings tab', 'Shows what you are owed, what has been paid out, and the deliveries behind each amount.'),
        ('•', 'Verified by operations', 'Send your ID and driving licence in your profile so the team can verify you and set up your payouts.'),
      ],
    ),
  ];

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final p = _pages[_page];
    final last = _page == _pages.length - 1;
    return Scaffold(
      body: SafeArea(
        child: Center(
          child: ConstrainedBox(
            constraints: const BoxConstraints(maxWidth: 560),
            child: Column(
              children: [
                Padding(
                  padding: const EdgeInsets.fromLTRB(16, 12, 8, 0),
                  child: Row(
                    children: [
                      if (_page > 0) RoundIconButton(svg: KoraIcons.back, tooltip: 'Back', onPressed: () => setState(() => _page--)) else const SizedBox(width: 52),
                      Expanded(
                        child: Row(
                          mainAxisAlignment: MainAxisAlignment.center,
                          children: [
                            for (var i = 0; i < _pages.length; i++)
                              AnimatedContainer(
                                duration: const Duration(milliseconds: 200),
                                width: i == _page ? 26 : 8,
                                height: 8,
                                margin: const EdgeInsets.symmetric(horizontal: 3),
                                decoration: BoxDecoration(color: i <= _page ? c.ink : c.line, borderRadius: BorderRadius.circular(4)),
                              ),
                          ],
                        ),
                      ),
                      TextButton(onPressed: widget.onDone, child: Text('Skip', style: TextStyle(color: c.muted, fontWeight: FontWeight.w600))),
                    ],
                  ),
                ),
                Expanded(
                  child: SingleChildScrollView(
                    key: ValueKey(_page),
                    padding: const EdgeInsets.fromLTRB(20, 24, 20, 16),
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Container(
                          width: 64,
                          height: 64,
                          decoration: BoxDecoration(color: c.primary, borderRadius: BorderRadius.circular(22)),
                          child: Center(child: KoraIcon(p.svg, size: 30, color: contrastInk(c.primary))),
                        ),
                        const SizedBox(height: 20),
                        Text(p.eyebrow.toUpperCase(), style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600, letterSpacing: 0.9, color: c.muted)),
                        const SizedBox(height: 6),
                        Text(p.title, style: const TextStyle(fontSize: 30, fontWeight: FontWeight.w600, letterSpacing: -0.8, height: 1.1)),
                        const SizedBox(height: 22),
                        for (final (mark, head, body) in p.points)
                          Padding(
                            padding: const EdgeInsets.only(bottom: 16),
                            child: Row(
                              crossAxisAlignment: CrossAxisAlignment.start,
                              children: [
                                Container(
                                  width: 32,
                                  height: 32,
                                  decoration: BoxDecoration(color: c.surface, shape: BoxShape.circle),
                                  child: Center(child: Text(mark, style: const TextStyle(fontWeight: FontWeight.w700))),
                                ),
                                const SizedBox(width: 14),
                                Expanded(
                                  child: Column(
                                    crossAxisAlignment: CrossAxisAlignment.start,
                                    children: [
                                      Text(head, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 16)),
                                      const SizedBox(height: 2),
                                      Text(body, style: TextStyle(color: c.muted, height: 1.4)),
                                    ],
                                  ),
                                ),
                              ],
                            ),
                          ),
                      ],
                    ),
                  ),
                ),
                Padding(
                  padding: const EdgeInsets.fromLTRB(20, 4, 20, 16),
                  child: PillCta(key: const Key('guide-next'), label: last ? 'Got it' : 'Next', onPressed: last ? widget.onDone : () => setState(() => _page++)),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

Future<void> markRiderGuideSeen(WidgetRef ref) => ref.read(localFlagsProvider).set(_guideFlag, true);

/// Before the first time a rider goes online: what will be shared, when, and why. Returns false if they decline.
Future<bool> confirmShareLocation(BuildContext context, WidgetRef ref) async {
  final flags = ref.read(localFlagsProvider);
  if (await flags.get(_locationFlag)) return true;
  if (!context.mounted) return false;
  final ok = await showDialog<bool>(
    context: context,
    builder: (ctx) => AlertDialog(
      title: const Text('Share your location while you work?'),
      content: const Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text('While you are online we share where you are so jobs near you reach you and customers can follow their delivery.'),
          SizedBox(height: 10),
          Text('• It continues with the screen off, with a notification showing.'),
          Text('• It stops as soon as you go offline.'),
          Text('• Your phone will ask for permission next.'),
        ],
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Not now')),
        TextButton(key: const Key('share-location-yes'), onPressed: () => Navigator.pop(ctx, true), child: const Text('Continue')),
      ],
    ),
  );
  if (ok != true) return false;
  await flags.set(_locationFlag, true);
  return true;
}

/// "Add your bank account" as a banner for a rider with no payout account yet (shown after the documents are in).
Widget? riderBankBanner(BuildContext context, WidgetRef ref, VoidCallback open) {
  final docs = ref.watch(applicantDocumentsProvider('/rider/profile')).value;
  final bank = ref.watch(riderBankProvider);
  if (docs == null || !docs.complete || bank.isLoading || (bank.value != null && bank.value!.usable) || bank.hasError) return null;
  final c = context.colors;
  return Material(
    color: c.primarySoft,
    borderRadius: BorderRadius.circular(24),
    child: InkWell(
      borderRadius: BorderRadius.circular(24),
      onTap: open,
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Row(
          children: [
            KoraIcon(KoraIcons.bank, size: 22, color: c.ink),
            const SizedBox(width: 12),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  const Text('Add your bank account', style: TextStyle(fontWeight: FontWeight.w600, fontSize: 15.5)),
                  Text('So operations can pay what you have earned.', style: TextStyle(color: c.muted, fontSize: 13)),
                ],
              ),
            ),
            KoraIcon(KoraIcons.chevron, size: 18, color: c.muted),
          ],
        ),
      ),
    ),
  );
}

/// "Send your ID and driving licence" as a banner until both are in, for a rider whose profile is incomplete.
Widget? riderDocumentsBanner(BuildContext context, WidgetRef ref, VoidCallback open) {
  final docs = ref.watch(applicantDocumentsProvider('/rider/profile')).value;
  if (docs == null || docs.complete) return null;
  final c = context.colors;
  return Material(
    color: c.warning.withValues(alpha: 0.16),
    borderRadius: BorderRadius.circular(24),
    child: InkWell(
      borderRadius: BorderRadius.circular(24),
      onTap: open,
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Row(
          children: [
            KoraIcon(KoraIcons.doc, size: 22, color: c.ink),
            const SizedBox(width: 12),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  const Text('Finish your profile', style: TextStyle(fontWeight: FontWeight.w600, fontSize: 15.5)),
                  Text('Send your ${docs.missing.map(documentKindLabelOf).join(' and ')} so operations can verify you.', style: TextStyle(color: c.muted, fontSize: 13)),
                ],
              ),
            ),
            KoraIcon(KoraIcons.chevron, size: 18, color: c.muted),
          ],
        ),
      ),
    ),
  );
}

String documentKindLabelOf(String kind) => switch (kind) {
  'id_document' => 'ID',
  'drivers_licence' => 'driving licence',
  _ => kind.replaceAll('_', ' '),
};
