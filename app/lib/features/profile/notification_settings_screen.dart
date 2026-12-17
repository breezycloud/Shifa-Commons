import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/kora_bar.dart';
import '../../core/widgets/widgets.dart';

/// How someone wants to be reached: notifications on this phone, and text messages for everything, only what matters, or nothing.
class NotificationSettings {
  NotificationSettings(this.push, this.sms);
  final bool push;

  /// 'all', 'important' or 'off'.
  final String sms;

  factory NotificationSettings.fromJson(Map<String, dynamic> j) => NotificationSettings(j['push'] as bool, j['sms'] as String);
  NotificationSettings copyWith({bool? push, String? sms}) => NotificationSettings(push ?? this.push, sms ?? this.sms);
}

final notificationSettingsProvider = FutureProvider.autoDispose<NotificationSettings>(
  (ref) async => NotificationSettings.fromJson(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/me/notification-settings')),
);

class NotificationSettingsScreen extends ConsumerStatefulWidget {
  const NotificationSettingsScreen({super.key});

  @override
  ConsumerState<NotificationSettingsScreen> createState() => _NotificationSettingsScreenState();
}

class _NotificationSettingsScreenState extends ConsumerState<NotificationSettingsScreen> {
  bool _saving = false;

  Future<void> _save(NotificationSettings next) async {
    setState(() => _saving = true);
    try {
      await ref.read(apiClientProvider).put<Object?>('/me/notification-settings', body: {'push': next.push, 'sms': next.sms});
      ref.invalidate(notificationSettingsProvider);
      if (mounted) showMessage(context, 'Saved');
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final settings = ref.watch(notificationSettingsProvider);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Notifications'),
      body: settings.when(
        loading: () => const LoadingView(),
        error: (e, _) => MessageView(
          icon: Icons.wifi_off_rounded,
          title: ApiException.from(e).message,
          actionLabel: 'Try again',
          onAction: () => ref.invalidate(notificationSettingsProvider),
        ),
        data: (s) => Center(
          child: ConstrainedBox(
            constraints: const BoxConstraints(maxWidth: 640),
            child: SingleChildScrollView(
              padding: EdgeInsets.fromLTRB(16, 8, 16, 24 + MediaQuery.paddingOf(context).bottom),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  const SectionHeader('On this phone'),
                  SurfaceCard(
                    padding: EdgeInsets.zero,
                    child: SwitchListTile(
                      key: const Key('notify-push'),
                      title: const Text('Notifications'),
                      subtitle: const Text('Order, delivery, consult and lab updates as they happen.'),
                      value: s.push,
                      onChanged: _saving ? null : (v) => _save(s.copyWith(push: v)),
                    ),
                  ),
                  const SizedBox(height: 24),
                  const SectionHeader('Text messages'),
                  Padding(
                    padding: const EdgeInsets.only(bottom: 8),
                    child: Text('Sign-in codes are always texted. This is about everything else.', style: TextStyle(color: c.muted)),
                  ),
                  SurfaceCard(
                    padding: EdgeInsets.zero,
                    child: RadioGroup<String>(
                      groupValue: s.sms,
                      onChanged: (v) {
                        if (!_saving && v != null) _save(s.copyWith(sms: v));
                      },
                      child: const Column(
                        children: [
                          RadioListTile<String>(
                            key: Key('sms-all'),
                            value: 'all',
                            title: Text('Everything that matters, and anything a notification missed'),
                            subtitle: Text('Recommended. You will not miss a delivery code or a consult.'),
                          ),
                          Divider(height: 1),
                          RadioListTile<String>(
                            key: Key('sms-important'),
                            value: 'important',
                            title: Text('Only what matters'),
                            subtitle: Text('Bookings, results, prescriptions, refunds and refills that are on hold.'),
                          ),
                          Divider(height: 1),
                          RadioListTile<String>(
                            key: Key('sms-off'),
                            value: 'off',
                            title: Text('No text messages'),
                            subtitle: Text('You rely on notifications and the app. If you turn those off too, you may miss a time-sensitive update.'),
                          ),
                        ],
                      ),
                    ),
                  ),
                  if (!s.push && s.sms == 'off')
                    Padding(
                      padding: const EdgeInsets.only(top: 12),
                      child: Text(
                        'Notifications and texts are both off. You will only see updates when you open the app.',
                        key: const Key('notify-warning'),
                        style: TextStyle(color: c.danger, fontWeight: FontWeight.w600),
                      ),
                    ),
                  const SizedBox(height: 16),
                  Text('Offers and news from Shifa are separate: see Privacy and data.', style: TextStyle(color: c.muted)),
                ],
              ),
            ),
          ),
        ),
      ),
    );
  }
}
