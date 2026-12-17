import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/actions.dart';
import '../../core/widgets/widgets.dart';
import '../admin_models.dart';
import '../admin_providers.dart';
import '../admin_shell.dart';
import '../row_card.dart';

const _kbTabs = ['documents', 'review', 'red-flags'];

/// Clinical governance console: curate approved knowledge documents, inspect flagged/guardrailed AI
/// turns, and audit the deterministic multilingual emergency red-flag catalog (admin & clinical_reviewer).
class KnowledgeBaseScreen extends StatelessWidget {
  const KnowledgeBaseScreen({super.key, this.tab});
  final String? tab;

  @override
  Widget build(BuildContext context) {
    final initial = _kbTabs.indexOf(tab ?? '').clamp(0, _kbTabs.length - 1);
    return DefaultTabController(
      key: ValueKey(initial),
      initialIndex: initial,
      length: _kbTabs.length,
      child: AdminPage(
        title: 'Knowledge & Safety',
        subtitle: 'Clinician-approved health guidance, safety output audit queue, and multilingual emergency rules',
        child: Column(
          children: [
            PillTabs(
              labels: const ['Documents', 'Safety review', 'Red-flag rules'],
              onTap: (i) => context.go('/knowledge-base?tab=${_kbTabs[i]}'),
            ),
            const Expanded(
              child: TabBarView(children: [_DocumentsTab(), _SafetyReviewTab(), _RedFlagsTab()]),
            ),
          ],
        ),
      ),
    );
  }
}

class _DocumentsTab extends ConsumerStatefulWidget {
  const _DocumentsTab();

  @override
  ConsumerState<_DocumentsTab> createState() => _DocumentsTabState();
}

class _DocumentsTabState extends ConsumerState<_DocumentsTab> {
  String _statusFilter = '';

  @override
  Widget build(BuildContext context) {
    final api = ref.read(apiClientProvider);
    void refresh() => ref.invalidate(kbDocumentsProvider);
    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(24, 12, 24, 4),
          child: Wrap(
            spacing: 8,
            runSpacing: 8,
            crossAxisAlignment: WrapCrossAlignment.center,
            alignment: WrapAlignment.spaceBetween,
            children: [
              SegmentedButton<String>(
                segments: const [
                  ButtonSegment(value: '', label: Text('All')),
                  ButtonSegment(value: 'draft', label: Text('Draft')),
                  ButtonSegment(value: 'approved', label: Text('Approved')),
                  ButtonSegment(value: 'retired', label: Text('Retired')),
                ],
                selected: {_statusFilter},
                onSelectionChanged: (s) => setState(() => _statusFilter = s.first),
              ),
              Wrap(
                spacing: 8,
                children: [
                  OutlinedButton.icon(
                    key: const Key('kb-reindex-btn'),
                    style: compactOutlined,
                    onPressed: () async {
                      try {
                        final res = await api.post<Map<String, dynamic>>('/admin/assistant/reindex');
                        if (context.mounted) {
                          final n = res['indexedSections'] ?? 0;
                          final msg = res['message'] as String? ?? 'Indexed $n approved sections.';
                          showMessage(context, msg);
                        }
                      } on ApiException catch (e) {
                        if (context.mounted) showMessage(context, e.message);
                      }
                    },
                    icon: const Icon(Icons.sync_rounded, size: 18),
                    label: const Text('Reindex vectors'),
                  ),
                  FilledButton.icon(
                    key: const Key('kb-new-doc-btn'),
                    style: compactButton,
                    onPressed: () async {
                      final added = await showDialog<bool>(context: context, builder: (_) => const _NewDocDialog());
                      if (added == true) refresh();
                    },
                    icon: const Icon(Icons.add_rounded, size: 18),
                    label: const Text('New guide'),
                  ),
                ],
              ),
            ],
          ),
        ),
        Expanded(
          child: asyncList<KbDocumentRow>(
            ref.watch(kbDocumentsProvider),
            retry: refresh,
            empty: 'No knowledge guides yet. Add a draft document and approve it to ground the assistant.',
            data: (all) {
              final list = _statusFilter.isEmpty ? all : all.where((d) => d.status == _statusFilter).toList();
              if (list.isEmpty) return Center(child: Text('No $_statusFilter documents.'));
              return ListView.separated(
                padding: const EdgeInsets.fromLTRB(24, 12, 24, 32),
                itemCount: list.length,
                separatorBuilder: (_, _) => const SizedBox(height: 8),
                itemBuilder: (_, i) {
                  final d = list[i];
                  return RowCard(
                    title: Row(
                      children: [
                        Expanded(child: Text(d.title)),
                        const SizedBox(width: 8),
                        StatusPill(humanStatus(d.status), tone: StatusPill.toneFor(d.status)),
                      ],
                    ),
                    subtitle: Text(
                      'Source: ${d.source} · ${d.locale} · ${d.sections} section(s) · v${d.version} · Added ${watDateTime(d.createdAt)}',
                    ),
                    trailing: Wrap(
                      spacing: 8,
                      children: [
                        if (d.status == 'draft')
                          FilledButton(
                            key: Key('kb-approve-${d.id}'),
                            style: compactButton,
                            onPressed: () => runAction(
                              context,
                              () => api.post<void>('/admin/assistant/documents/${d.id}/approve'),
                              'Approved "${d.title}" for retrieval',
                              after: refresh,
                            ),
                            child: const Text('Approve'),
                          ),
                        if (d.status != 'retired')
                          OutlinedButton(
                            key: Key('kb-retire-${d.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              if (!await confirm(
                                context,
                                title: 'Retire "${d.title}"?',
                                body: 'It will immediately stop being retrieved by the assistant.',
                                yes: 'Retire',
                              )) {
                                return;
                              }
                              if (!context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>('/admin/assistant/documents/${d.id}/retire'),
                                'Guide retired',
                                after: refresh,
                              );
                            },
                            child: const Text('Retire'),
                          ),
                      ],
                    ),
                  );
                },
              );
            },
          ),
        ),
      ],
    );
  }
}

class _NewDocDialog extends ConsumerStatefulWidget {
  const _NewDocDialog();

  @override
  ConsumerState<_NewDocDialog> createState() => _NewDocDialogState();
}

class _NewDocDialogState extends ConsumerState<_NewDocDialog> {
  final _title = TextEditingController();
  final _source = TextEditingController();
  final _locale = TextEditingController(text: 'en-NG');
  final _content = TextEditingController();
  bool _saving = false;
  String? _error;

  @override
  void dispose() {
    _title.dispose();
    _source.dispose();
    _locale.dispose();
    _content.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    setState(() {
      _saving = true;
      _error = null;
    });
    try {
      await ref.read(apiClientProvider).post<Map<String, dynamic>>(
        '/admin/assistant/documents',
        body: {
          'title': _title.text.trim(),
          'source': _source.text.trim(),
          'locale': _locale.text.trim().isEmpty ? 'en-NG' : _locale.text.trim(),
          'content': _content.text.trim(),
        },
      );
      if (mounted) Navigator.pop(context, true);
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return AlertDialog(
      title: const Text('Add draft knowledge guide'),
      content: SizedBox(
        width: 520,
        child: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              TextField(
                key: const Key('kb-doc-title'),
                controller: _title,
                decoration: const InputDecoration(labelText: 'Title', hintText: 'e.g. Oral Rehydration Therapy (ORS)'),
              ),
              const SizedBox(height: 10),
              TextField(
                key: const Key('kb-doc-source'),
                controller: _source,
                decoration: const InputDecoration(labelText: 'Clinical source', hintText: 'e.g. FMOH Primary Health Care Standing Orders'),
              ),
              const SizedBox(height: 10),
              TextField(
                key: const Key('kb-doc-locale'),
                controller: _locale,
                decoration: const InputDecoration(labelText: 'Locale'),
              ),
              const SizedBox(height: 10),
              TextField(
                key: const Key('kb-doc-content'),
                controller: _content,
                minLines: 5,
                maxLines: 10,
                decoration: const InputDecoration(
                  labelText: 'Markdown or plain-text clinical guidance',
                  hintText: '# Section Heading\nApproved patient instructions…',
                  alignLabelWithHint: true,
                ),
              ),
              if (_error != null) ...[
                const SizedBox(height: 10),
                Text(_error!, style: TextStyle(color: c.danger, fontWeight: FontWeight.w600)),
              ],
            ],
          ),
        ),
      ),
      actions: [
        TextButton(onPressed: _saving ? null : () => Navigator.pop(context, false), child: const Text('Cancel')),
        FilledButton(
          key: const Key('kb-doc-save'),
          style: compactButton,
          onPressed: _saving ? null : _submit,
          child: Text(_saving ? 'Saving…' : 'Save draft'),
        ),
      ],
    );
  }
}

class _SafetyReviewTab extends ConsumerWidget {
  const _SafetyReviewTab();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    return asyncList<SafetyReviewItem>(
      ref.watch(safetyReviewProvider),
      retry: () => ref.invalidate(safetyReviewProvider),
      empty: 'No safety incidents, red-flag triggers, or negative feedback recorded yet.',
      data: (list) => ListView.separated(
        padding: const EdgeInsets.fromLTRB(24, 16, 24, 32),
        itemCount: list.length,
        separatorBuilder: (_, _) => const SizedBox(height: 8),
        itemBuilder: (_, i) {
          final item = list[i];
          return RowCard(
            title: Wrap(
              spacing: 8,
              runSpacing: 6,
              crossAxisAlignment: WrapCrossAlignment.center,
              children: [
                Text('Message #${item.messageId}'),
                if (item.redFlag != null) StatusPill('Emergency: ${item.redFlag}', tone: Tone.bad),
                if (item.guardrailTriggered) const StatusPill('Guardrail blocked', tone: Tone.bad),
                if (item.helpful == false) const StatusPill('Marked unhelpful', tone: Tone.warn),
                if (item.engineProvider != null) StatusPill(item.engineProvider!, tone: Tone.info),
              ],
            ),
            subtitle: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(item.answer, maxLines: 4, overflow: TextOverflow.ellipsis),
                if (item.comment != null && item.comment!.isNotEmpty) ...[
                  const SizedBox(height: 4),
                  Text('Patient note: "${item.comment!}"', style: TextStyle(color: c.ink, fontWeight: FontWeight.w600)),
                ],
                const SizedBox(height: 2),
                Text(watDateTime(item.createdAt), style: TextStyle(color: c.muted, fontSize: 12)),
              ],
            ),
          );
        },
      ),
    );
  }
}

class _RedFlagsTab extends ConsumerStatefulWidget {
  const _RedFlagsTab();

  @override
  ConsumerState<_RedFlagsTab> createState() => _RedFlagsTabState();
}

class _RedFlagsTabState extends ConsumerState<_RedFlagsTab> {
  String _lang = '';

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return ref
        .watch(redFlagCatalogProvider)
        .when(
          loading: () => const LoadingView(),
          error: (e, _) => MessageView(
            icon: Icons.wifi_off_rounded,
            title: ApiException.from(e).message,
            actionLabel: 'Try again',
            onAction: () => ref.invalidate(redFlagCatalogProvider),
          ),
          data: (catalog) {
            final rules = _lang.isEmpty ? catalog.rules : catalog.rules.where((r) => r.language == _lang).toList();
            return Column(
              children: [
                Padding(
                  padding: const EdgeInsets.fromLTRB(24, 12, 24, 6),
                  child: Row(
                    children: [
                      Expanded(
                        child: Text(
                          'Catalog v${catalog.version} · ${catalog.ruleCount} deterministic rules (${catalog.languages.join(', ')})',
                          style: TextStyle(color: c.muted, fontWeight: FontWeight.w600),
                        ),
                      ),
                    ],
                  ),
                ),
                FilterChips<String>(
                  options: [
                    const ('', 'All languages'),
                    for (final l in catalog.languages) (l, l.toUpperCase()),
                  ],
                  selected: _lang,
                  onSelected: (v) => setState(() => _lang = v),
                ),
                Expanded(
                  child: ListView.separated(
                    padding: const EdgeInsets.fromLTRB(24, 8, 24, 32),
                    itemCount: rules.length,
                    separatorBuilder: (_, _) => const SizedBox(height: 8),
                    itemBuilder: (_, i) {
                      final r = rules[i];
                      final reviewed = r.reviewStatus == 'baseline_reviewed';
                      return RowCard(
                        title: Wrap(
                          spacing: 8,
                          runSpacing: 6,
                          crossAxisAlignment: WrapCrossAlignment.center,
                          children: [
                            Text(r.id),
                            StatusPill(r.language.toUpperCase(), tone: Tone.info),
                            StatusPill(humanStatus(r.category), tone: Tone.bad),
                            StatusPill(
                              reviewed ? 'Baseline reviewed' : 'Community draft — pending review',
                              tone: reviewed ? Tone.good : Tone.warn,
                            ),
                          ],
                        ),
                        subtitle: Text(r.advice),
                      );
                    },
                  ),
                ),
              ],
            );
          },
        );
  }
}
