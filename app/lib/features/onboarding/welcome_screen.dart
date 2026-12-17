import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/config.dart';
import '../../core/push/push.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/kora_bar.dart';
import '../../core/widgets/widgets.dart';
import '../checkout/address_sheet.dart';
import '../profile/profile_models.dart';

/// Four short steps for someone who has just signed up: what Shifa does, a name and a delivery address, what they are happy
/// for us to use, and notifications. Every step can be skipped, and the whole thing is shown once.
class WelcomeScreen extends ConsumerStatefulWidget {
  const WelcomeScreen({super.key});

  @override
  ConsumerState<WelcomeScreen> createState() => _WelcomeScreenState();
}

class _WelcomeScreenState extends ConsumerState<WelcomeScreen> {
  static const _steps = 4;
  final _name = TextEditingController();
  int _step = 0;
  bool _assistant = false, _marketing = false, _busy = false, _notified = false;

  @override
  void dispose() {
    _name.dispose();
    super.dispose();
  }

  Future<void> _finish() async {
    if (_busy) return;
    setState(() => _busy = true);
    final api = ref.read(apiClientProvider);
    try {
      // The choices are best effort: a failed save must never trap someone in the welcome.
      if (_name.text.trim().isNotEmpty) await api.put<void>('/me', body: {'fullName': _name.text.trim()}).catchError((Object _) {});
      for (final (purpose, on) in [(ConsentPurpose.assistant, _assistant), (ConsentPurpose.marketing, _marketing)]) {
        if (on) await api.post<void>('/me/consents', body: {'purpose': purpose, 'granted': true, 'version': ConsentPurpose.version}).catchError((Object _) {});
      }
      await api.post<void>('/me/onboarding/complete');
      ref.invalidate(meProvider);
      if (mounted) context.go('/');
    } on ApiException catch (e) {
      if (mounted) {
        showMessage(context, e.message);
        setState(() => _busy = false);
      }
    }
  }

  void _next() => _step == _steps - 1 ? _finish() : setState(() => _step++);

  Future<void> _turnOnNotifications() async {
    await ref.read(pushRegistrationProvider).register();
    if (mounted) setState(() => _notified = true);
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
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
                      if (_step > 0) RoundIconButton(svg: KoraIcons.back, tooltip: 'Back', onPressed: () => setState(() => _step--)) else const SizedBox(width: 52),
                      Expanded(
                        child: Row(
                          mainAxisAlignment: MainAxisAlignment.center,
                          children: [
                            for (var i = 0; i < _steps; i++)
                              AnimatedContainer(
                                duration: const Duration(milliseconds: 200),
                                width: i == _step ? 26 : 8,
                                height: 8,
                                margin: const EdgeInsets.symmetric(horizontal: 3),
                                decoration: BoxDecoration(color: i <= _step ? c.ink : c.line, borderRadius: BorderRadius.circular(4)),
                              ),
                          ],
                        ),
                      ),
                      TextButton(key: const Key('welcome-skip'), onPressed: _busy ? null : _finish, child: Text('Skip', style: TextStyle(color: c.muted, fontWeight: FontWeight.w600))),
                    ],
                  ),
                ),
                Expanded(
                  child: AnimatedSwitcher(
                    duration: const Duration(milliseconds: 220),
                    child: SingleChildScrollView(
                      key: ValueKey(_step),
                      padding: const EdgeInsets.fromLTRB(20, 16, 20, 16),
                      child: switch (_step) {
                        0 => _intro(context),
                        1 => _deliver(context),
                        2 => _privacy(context),
                        _ => _notify(context),
                      },
                    ),
                  ),
                ),
                Padding(
                  padding: const EdgeInsets.fromLTRB(20, 4, 20, 16),
                  child: PillCta(
                    key: const Key('welcome-next'),
                    label: _step == _steps - 1 ? 'Start using ${AppConfig.brandName}' : 'Continue',
                    loading: _busy,
                    onPressed: _busy ? null : _next,
                  ),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }

  Widget _heading(String eyebrow, String title, String lead) => Column(
    crossAxisAlignment: CrossAxisAlignment.start,
    children: [
      Text(eyebrow.toUpperCase(), style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600, letterSpacing: 0.9, color: context.colors.muted)),
      const SizedBox(height: 6),
      Text(title, style: const TextStyle(fontSize: 32, fontWeight: FontWeight.w600, letterSpacing: -0.9, height: 1.08)),
      const SizedBox(height: 10),
      Text(lead, style: TextStyle(fontSize: 15.5, height: 1.4, color: context.colors.muted)),
    ],
  );

  Widget _intro(BuildContext context) {
    final c = context.colors;
    Widget point(String svg, Color tone, String title, String body) => Padding(
      padding: const EdgeInsets.only(bottom: 14),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Container(
            width: 48,
            height: 48,
            decoration: BoxDecoration(color: tone, borderRadius: BorderRadius.circular(16)),
            child: Center(child: KoraIcon(svg, size: 22, color: contrastInk(tone))),
          ),
          const SizedBox(width: 14),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(title, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 16)),
                Text(body, style: TextStyle(color: c.muted, height: 1.35)),
              ],
            ),
          ),
        ],
      ),
    );
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        _heading('Welcome', 'Care that comes to you', '${AppConfig.brandName} connects you with licensed pharmacies, doctors and labs across Abuja.'),
        const SizedBox(height: 24),
        point(KoraIcons.bag, c.primarySoft, 'Medicines, delivered', 'Compare nearby pharmacies and get them to your door, or collect.'),
        point(KoraIcons.steth, c.lilacSoft, 'Talk to a doctor', 'Chat, video or in person, and get an e-prescription.'),
        point(KoraIcons.flask, c.accentSoft, 'Lab tests at home', 'Book a collection and read your results in the app.'),
        const SizedBox(height: 8),
        Text('What should we call you?', style: TextStyle(color: c.muted, fontWeight: FontWeight.w600)),
        const SizedBox(height: 8),
        TextField(key: const Key('welcome-name'), controller: _name, textCapitalization: TextCapitalization.words, textInputAction: TextInputAction.done, decoration: const InputDecoration(hintText: 'Your name')),
      ],
    );
  }

  Widget _deliver(BuildContext context) {
    final c = context.colors;
    final addresses = ref.watch(addressesProvider).value ?? const [];
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        _heading('Delivery', 'Where should we deliver?', 'Save an address now and checkout takes seconds. We also use it to show pharmacies near you.'),
        const SizedBox(height: 20),
        for (final a in addresses)
          Padding(
            padding: const EdgeInsets.only(bottom: 10),
            child: SurfaceCard(
              child: Row(
                children: [
                  KoraIcon(KoraIcons.pin, size: 22, color: c.ink),
                  const SizedBox(width: 12),
                  Expanded(child: Text('${a.label} · ${a.line1}', maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w600))),
                  KoraIcon(KoraIcons.check, size: 20, color: c.success),
                ],
              ),
            ),
          ),
        OutlinedButton.icon(
          key: const Key('welcome-add-address'),
          onPressed: () async {
            await showAddAddressSheet(context);
            ref.invalidate(addressesProvider);
          },
          icon: KoraIcon(KoraIcons.plus, size: 18, color: c.ink),
          label: Text(addresses.isEmpty ? 'Add your address' : 'Add another'),
        ),
        const SizedBox(height: 12),
        Text('You can skip this and add addresses later in Profile.', style: TextStyle(color: c.muted, fontSize: 13)),
      ],
    );
  }

  Widget _privacy(BuildContext context) {
    final c = context.colors;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        _heading('Privacy', 'You choose what we use', 'Your health details are encrypted and shared with no one unless you say so. Both of these are off until you turn them on.'),
        const SizedBox(height: 16),
        SurfaceCard(
          padding: EdgeInsets.zero,
          child: Column(
            children: [
              SwitchListTile(
                key: const Key('welcome-assistant'),
                title: const Text('Let the assistant use my health profile'),
                subtitle: const Text('So its answers take your allergies and medicines into account.'),
                value: _assistant,
                onChanged: (v) => setState(() => _assistant = v),
              ),
              const Divider(height: 1),
              SwitchListTile(
                key: const Key('welcome-marketing'),
                title: const Text('Offers and news from ${AppConfig.brandName}'),
                subtitle: const Text('Messages that are not about your orders.'),
                value: _marketing,
                onChanged: (v) => setState(() => _marketing = v),
              ),
            ],
          ),
        ),
        const SizedBox(height: 12),
        Row(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Padding(padding: const EdgeInsets.only(top: 2), child: KoraIcon(KoraIcons.shield, size: 16, color: c.muted)),
            const SizedBox(width: 8),
            Expanded(child: Text('Change either at any time in Profile › Privacy and data, where you can also download or delete everything we hold.', style: TextStyle(color: c.muted, fontSize: 13, height: 1.4))),
          ],
        ),
      ],
    );
  }

  Widget _notify(BuildContext context) {
    final c = context.colors;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        _heading('Updates', 'Stay in the loop', 'We send a notification when a pharmacy accepts your order, when your rider is close, and when a doctor or lab has something for you.'),
        const SizedBox(height: 24),
        Container(
          padding: const EdgeInsets.all(20),
          decoration: BoxDecoration(color: c.primarySoft, borderRadius: BorderRadius.circular(28)),
          child: Row(
            children: [
              Container(
                width: 52,
                height: 52,
                decoration: BoxDecoration(color: c.surface, shape: BoxShape.circle),
                child: Center(child: KoraIcon(KoraIcons.bell, size: 24, color: c.ink)),
              ),
              const SizedBox(width: 14),
              Expanded(
                child: _notified
                    ? Text('Notifications are on. You can change this in your phone\'s settings.', style: TextStyle(color: c.ink, fontWeight: FontWeight.w600, height: 1.35))
                    : Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          const Text('Allow notifications', style: TextStyle(fontWeight: FontWeight.w600, fontSize: 16)),
                          const SizedBox(height: 8),
                          FilledButton(key: const Key('welcome-notify'), style: compactButton, onPressed: _turnOnNotifications, child: const Text('Turn on')),
                        ],
                      ),
              ),
            ],
          ),
        ),
        const SizedBox(height: 12),
        Text('We always text you about orders too, so nothing is missed if you say no.', style: TextStyle(color: c.muted, fontSize: 13)),
      ],
    );
  }
}
