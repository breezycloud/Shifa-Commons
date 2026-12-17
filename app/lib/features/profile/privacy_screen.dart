import '../../core/widgets/kora_bar.dart';
import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/auth/auth_controller.dart';
import '../../core/config.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/actions.dart';
import '../../core/widgets/widgets.dart';
import 'profile_models.dart';
import 'profile_providers.dart';

/// What Shifa Commons may do with a patient's data, a copy of it, and deleting the account (NDPA 2023).
class PrivacyScreen extends ConsumerStatefulWidget {
  const PrivacyScreen({super.key});

  @override
  ConsumerState<PrivacyScreen> createState() => _PrivacyScreenState();
}

class _PrivacyScreenState extends ConsumerState<PrivacyScreen> {
  final _changing = <String>{};
  bool _exporting = false;

  Future<void> _setConsent(String purpose, bool granted) async {
    setState(() => _changing.add(purpose));
    await runAction(
      context,
      () => ref.read(apiClientProvider).post<void>('/me/consents', body: {'purpose': purpose, 'granted': granted, 'version': ConsentPurpose.version}),
      granted ? 'Turned on' : 'Turned off',
      after: () => ref.invalidate(consentsProvider),
    );
    if (mounted) setState(() => _changing.remove(purpose));
  }

  Future<void> _download() async {
    setState(() => _exporting = true);
    try {
      final data = await ref.read(apiClientProvider).get<Map<String, dynamic>>('/me/data-export');
      final bytes = utf8.encode(const JsonEncoder.withIndent('  ').convert(data));
      final saved = await ref.read(dataSaverProvider)('shifa-my-data.json', bytes);
      if (mounted && saved) showMessage(context, 'Your data was saved.');
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _exporting = false);
    }
  }

  Future<void> _delete() async {
    final sure = await showDialog<bool>(context: context, builder: (_) => const _ConfirmDelete()) ?? false;
    if (!sure || !mounted) return;
    try {
      await ref.read(apiClientProvider).post<void>('/me/delete-account', body: {'confirm': 'DELETE'});
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message); // e.g. an order or consult still open
      return;
    }
    await ref.read(authProvider.notifier).signOut();
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final consents = ref.watch(consentsProvider);
    final on = consents.value ?? const <String, bool>{};
    return Scaffold(
      appBar: const KoraAppBar(title: 'Privacy and data'),
      body: Center(
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 640),
          child: ListView(
            padding: EdgeInsets.fromLTRB(16, 8, 16, 24 + MediaQuery.paddingOf(context).bottom),
            children: [
              const SectionHeader('Your choices'),
              if (consents.hasError)
                Padding(
                  padding: const EdgeInsets.symmetric(vertical: 8),
                  child: Text(ApiException.from(consents.error!).message, style: TextStyle(color: c.danger)),
                ),
              SurfaceCard(
                padding: EdgeInsets.zero,
                child: Column(
                  children: [
                    SwitchListTile(
                      key: const Key('consent-assistant'),
                      title: const Text('Let the assistant use my health profile'),
                      subtitle: const Text('So its answers take your allergies and medicines into account. Off by default.'),
                      value: on[ConsentPurpose.assistant] ?? false,
                      onChanged: consents.isLoading || _changing.contains(ConsentPurpose.assistant)
                          ? null
                          : (v) => _setConsent(ConsentPurpose.assistant, v),
                    ),
                    const Divider(height: 1),
                    SwitchListTile(
                      key: const Key('consent-marketing'),
                      title: const Text('Offers and news from ${AppConfig.brandName}'),
                      subtitle: const Text('Messages that are not about your orders. Off by default.'),
                      value: on[ConsentPurpose.marketing] ?? false,
                      onChanged: consents.isLoading || _changing.contains(ConsentPurpose.marketing)
                          ? null
                          : (v) => _setConsent(ConsentPurpose.marketing, v),
                    ),
                  ],
                ),
              ),
              const SizedBox(height: 24),
              const SectionHeader('Your data'),
              Text(
                'A copy of everything ${AppConfig.brandName} holds about you: profile, addresses, health profile, orders, consults and lab bookings.',
                style: TextStyle(color: c.muted),
              ),
              const SizedBox(height: 10),
              OutlinedButton.icon(
                key: const Key('download'),
                onPressed: _exporting ? null : _download,
                icon: const Icon(Icons.download_rounded),
                label: Text(_exporting ? 'Preparing…' : 'Download my data'),
              ),
              const SizedBox(height: 24),
              const SectionHeader('Delete my account'),
              Text(
                'Your profile, addresses and health details are erased and you are signed out everywhere. Records the law makes us keep, such as payments and prescriptions, are kept without your name. This cannot be undone. An order or consult still in progress must finish first.',
                style: TextStyle(color: c.muted),
              ),
              const SizedBox(height: 10),
              OutlinedButton.icon(
                key: const Key('delete'),
                style: OutlinedButton.styleFrom(
                  foregroundColor: c.danger,
                  side: BorderSide(color: c.danger),
                ),
                onPressed: _delete,
                icon: const Icon(Icons.delete_outline_rounded),
                label: const Text('Delete my account'),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

/// Deleting needs the word typed out, so it cannot happen by a stray tap.
class _ConfirmDelete extends StatefulWidget {
  const _ConfirmDelete();

  @override
  State<_ConfirmDelete> createState() => _ConfirmDeleteState();
}

class _ConfirmDeleteState extends State<_ConfirmDelete> {
  final _word = TextEditingController();

  @override
  void dispose() {
    _word.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('Delete your account?'),
    content: Column(
      mainAxisSize: MainAxisSize.min,
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        const Text('This cannot be undone. Type DELETE to confirm.'),
        const SizedBox(height: 12),
        TextField(
          key: const Key('deleteWord'),
          controller: _word,
          autofocus: true,
          textCapitalization: TextCapitalization.characters,
          decoration: const InputDecoration(hintText: 'DELETE'),
          onChanged: (_) => setState(() {}),
        ),
      ],
    ),
    actions: [
      TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Keep my account')),
      FilledButton(
        key: const Key('confirmDelete'),
        style: compactButton,
        onPressed: _word.text.trim() == 'DELETE' ? () => Navigator.pop(context, true) : null,
        child: const Text('Delete'),
      ),
    ],
  );
}
