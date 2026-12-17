import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/actions.dart';
import '../../core/widgets/widgets.dart';
import '../admin_models.dart';
import '../admin_providers.dart';
import '../admin_shell.dart';

/// The outside services the platform runs on (text messages, video, the health assistant): set up here by the platform admin. Values are
/// stored encrypted, each is checked with the service before it is saved, and they are used straight away. Nothing secret is shown again.
class IntegrationsScreen extends ConsumerWidget {
  const IntegrationsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    return AdminPage(
      title: 'Integrations',
      subtitle:
          'Settings for the services Shifa Commons relies on. Values are stored encrypted, verified with the service first, and take effect at once.',
      child: asyncList<IntegrationInfo>(
        ref.watch(integrationsProvider),
        retry: () => ref.invalidate(integrationsProvider),
        empty: 'Nothing to set up',
        data: (list) => ListView.separated(
          padding: const EdgeInsets.fromLTRB(24, 8, 24, 32),
          itemCount: list.length,
          separatorBuilder: (_, _) => const SizedBox(height: 12),
          itemBuilder: (_, i) => _IntegrationCard(
            info: list[i],
            onChanged: () => ref.invalidate(integrationsProvider),
            dailyReady: list.any((x) => x.id == 'daily' && x.configured),
          ),
        ),
      ),
    );
  }
}

/// How a choice reads on screen (the API's own word is kept when it is already what people call it).
String choiceLabel(String value) => switch (value) {
  'builtin' => 'Built-in (in the app)',
  'daily' => 'Daily',
  'extractive' => 'Extractive KB (zero LLM)',
  'openai_compatible' => 'OpenAI-compatible (Ollama / vLLM)',
  'claude' => 'Anthropic Claude',
  'disabled' => 'Disabled (emergency detection only)',
  'true' => 'Yes',
  'false' => 'No',
  _ => value,
};

class _IntegrationCard extends ConsumerWidget {
  const _IntegrationCard({required this.info, required this.onChanged, this.dailyReady = false});
  final IntegrationInfo info;
  final VoidCallback onChanged;

  /// Whether Daily has its key: the video card says so when calls are set to run on Daily without one.
  final bool dailyReady;

  /// The video card says where calls run, not just "set up": that is the choice being made on it.
  (String, Tone) get _pill {
    if (info.id != 'video') return info.configured ? ('Set up', Tone.good) : ('Not set up', Tone.warn);
    final provider = info.fields.where((f) => f.name == 'provider').firstOrNull?.value;
    if (provider == 'builtin') {
      final relay = info.fields.any((f) => f.name == 'turnUrls' && f.value != null);
      return relay ? ('Built-in', Tone.good) : ('Built-in, no relay', Tone.warn);
    }
    return dailyReady ? ('Daily', Tone.good) : ('Daily, no key: video is off', Tone.warn);
  }

  String _source(String? s) => switch (s) {
    'database' => 'saved here',
    'server' => 'from the server settings',
    'default' => 'default',
    _ => '',
  };

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final api = ref.read(apiClientProvider);
    return SurfaceCard(
      key: Key('integration-${info.id}'),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Expanded(
                child: Text(info.label, style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 17)),
              ),
              StatusPill(_pill.$1, key: Key('integration-pill-${info.id}'), tone: _pill.$2),
            ],
          ),
          const SizedBox(height: 4),
          Text(info.description, style: TextStyle(color: c.muted, height: 1.4)),
          const SizedBox(height: 12),
          for (final f in info.fields)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 3),
              child: Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  SizedBox(
                    width: 150,
                    child: Text(f.label, style: TextStyle(color: c.muted)),
                  ),
                  Expanded(
                    child: Text.rich(
                      TextSpan(
                        children: [
                          TextSpan(
                            text: f.choices != null && f.value != null ? choiceLabel(f.value!) : f.shown,
                            style: TextStyle(fontWeight: FontWeight.w600, color: f.source == null ? c.muted : c.ink),
                          ),
                          if (_source(f.source).isNotEmpty)
                            TextSpan(
                              text: '  ·  ${_source(f.source)}',
                              style: TextStyle(color: c.muted, fontSize: 12.5),
                            ),
                        ],
                      ),
                      key: Key('integration-${info.id}-${f.name}'),
                    ),
                  ),
                ],
              ),
            ),
          const SizedBox(height: 10),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              FilledButton(
                key: Key('integration-edit-${info.id}'),
                style: compactButton,
                onPressed: () async {
                  final saved = await showDialog<String?>(
                    context: context,
                    builder: (_) => _IntegrationDialog(info: info),
                  );
                  if (saved != null) {
                    onChanged();
                    if (context.mounted) showMessage(context, saved);
                  }
                },
                child: Text(info.configured ? 'Change settings' : 'Set up'),
              ),
              if (info.configured)
                OutlinedButton(
                  key: Key('integration-check-${info.id}'),
                  style: compactOutlined,
                  onPressed: () async {
                    try {
                      final r = await api.post<Map<String, dynamic>>('/admin/integrations/${info.id}/check');
                      if (context.mounted) showMessage(context, r['message'] as String);
                    } on ApiException catch (e) {
                      if (context.mounted) showMessage(context, e.message);
                    }
                  },
                  child: const Text('Check connection'),
                ),
              if (info.hasSaved)
                TextButton(
                  key: Key('integration-remove-${info.id}'),
                  onPressed: () async {
                    if (!await confirm(
                      context,
                      title: 'Remove the saved settings?',
                      body:
                          'What was saved here for ${info.label} is deleted. The server\'s own settings, if it has any, are used again; otherwise this service stops working.',
                      yes: 'Remove',
                    )) {
                      return;
                    }
                    if (!context.mounted) return;
                    await runAction(context, () => api.delete<void>('/admin/integrations/${info.id}'), 'Removed', after: onChanged);
                  },
                  child: Text('Remove saved settings', style: TextStyle(color: c.danger)),
                ),
            ],
          ),
          if (info.changedAt != null)
            Padding(
              padding: const EdgeInsets.only(top: 8),
              child: Text('Changed ${watDateTime(info.changedAt!)}', style: TextStyle(color: c.muted, fontSize: 12.5)),
            ),
        ],
      ),
    );
  }
}

class _IntegrationDialog extends ConsumerStatefulWidget {
  const _IntegrationDialog({required this.info});
  final IntegrationInfo info;

  @override
  ConsumerState<_IntegrationDialog> createState() => _IntegrationDialogState();
}

class _IntegrationDialogState extends ConsumerState<_IntegrationDialog> {
  late final Map<String, TextEditingController> _text = {
    for (final f in widget.info.fields)
      f.name: TextEditingController(text: f.secret || f.choices != null ? '' : (f.source == 'database' ? f.value ?? '' : '')),
  };
  late final Map<String, String?> _choice = {for (final f in widget.info.fields.where((f) => f.choices != null)) f.name: null};
  final _show = <String>{};
  bool _saving = false;
  String? _error;

  @override
  void dispose() {
    for (final c in _text.values) {
      c.dispose();
    }
    super.dispose();
  }

  Future<void> _save() async {
    final values = <String, String?>{};
    for (final f in widget.info.fields) {
      final v = f.choices != null ? _choice[f.name] : _text[f.name]!.text.trim();
      if (v != null && v.isNotEmpty) values[f.name] = v;
    }
    if (values.isEmpty) return setState(() => _error = 'Enter at least one value.');
    setState(() {
      _saving = true;
      _error = null;
    });
    try {
      final r = await ref.read(apiClientProvider).put<Map<String, dynamic>>('/admin/integrations/${widget.info.id}', body: {'values': values});
      if (mounted) Navigator.pop(context, 'Saved. ${r['check'] ?? ''}'.trim());
    } on ApiException catch (e) {
      if (mounted) setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final info = widget.info;
    final c = context.colors;
    return AlertDialog(
      title: Text(info.configured ? 'Change ${info.label}' : 'Set up ${info.label}'),
      content: SizedBox(
        width: 480,
        child: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              if (info.configured)
                Padding(
                  padding: const EdgeInsets.only(bottom: 10),
                  child: Text('Leave a field empty to keep what is set now.', style: TextStyle(color: c.muted)),
                ),
              for (final f in info.fields) ...[
                if (f.choices != null)
                  DropdownButtonFormField<String>(
                    key: Key('integration-field-${f.name}'),
                    initialValue: _choice[f.name],
                    decoration: InputDecoration(labelText: f.label, helperText: f.help, helperMaxLines: 3),
                    items: [for (final ch in f.choices!) DropdownMenuItem(value: ch, child: Text(choiceLabel(ch)))],
                    onChanged: (v) => setState(() => _choice[f.name] = v),
                  )
                else
                  TextField(
                    key: Key('integration-field-${f.name}'),
                    controller: _text[f.name],
                    obscureText: f.secret && !_show.contains(f.name),
                    autocorrect: false,
                    enableSuggestions: false,
                    decoration: InputDecoration(
                      labelText: f.label + (f.required ? '' : ' (optional)'),
                      hintText: f.secret ? (f.hint != null ? 'Currently ${f.hint}' : null) : (f.value != null ? 'Currently ${f.value}' : null),
                      helperText: f.help,
                      helperMaxLines: 3,
                      suffixIcon: f.secret
                          ? IconButton(
                              icon: Icon(_show.contains(f.name) ? Icons.visibility_off_rounded : Icons.visibility_rounded),
                              onPressed: () => setState(() => _show.contains(f.name) ? _show.remove(f.name) : _show.add(f.name)),
                            )
                          : null,
                    ),
                  ),
                const SizedBox(height: 12),
              ],
              if (_error != null)
                Text(
                  _error!,
                  key: const Key('integration-error'),
                  style: TextStyle(color: c.danger, fontWeight: FontWeight.w600),
                ),
            ],
          ),
        ),
      ),
      actions: [
        TextButton(onPressed: _saving ? null : () => Navigator.pop(context), child: const Text('Cancel')),
        FilledButton(
          key: const Key('integration-save'),
          style: compactButton,
          onPressed: _saving ? null : _save,
          child: Text(_saving ? 'Checking…' : 'Check and save'),
        ),
      ],
    );
  }
}
