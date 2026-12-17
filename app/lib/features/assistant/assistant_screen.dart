import '../../core/widgets/kora_bar.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:url_launcher/url_launcher.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/config.dart';
import '../../core/public_config.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/widgets.dart';
import 'offline_red_flags.dart';

class _Turn {
  _Turn.user(this.text) : reply = null, failed = null;
  _Turn.assistant(AssistantReply this.reply) : text = reply.text, failed = null;
  _Turn.failure(String this.failed) : text = failed, reply = null;
  final String text;
  final AssistantReply? reply;
  final String? failed;
  bool get isUser => reply == null && failed == null;
}

class AssistantScreen extends ConsumerStatefulWidget {
  const AssistantScreen({super.key});

  @override
  ConsumerState<AssistantScreen> createState() => _AssistantScreenState();
}

class _AssistantScreenState extends ConsumerState<AssistantScreen> {
  final _input = TextEditingController();
  final _scroll = ScrollController();
  final _turns = <_Turn>[];
  final _feedbackByMsg = <int, bool>{};
  String? _conversationId;
  bool _sending = false;

  void _resetChat() {
    setState(() {
      _turns.clear();
      _feedbackByMsg.clear();
      _conversationId = null;
    });
  }

  @override
  void dispose() {
    _input.dispose();
    _scroll.dispose();
    super.dispose();
  }

  Future<void> _send([String? preset]) async {
    final text = (preset ?? _input.text).trim();
    if (text.isEmpty || _sending) return;
    setState(() {
      _turns.add(_Turn.user(text));
      _sending = true;
      _input.clear();
    });
    _scrollToEnd();
    final api = ref.read(apiClientProvider);
    final emergencyNumbers = ref.read(activePublicConfigProvider).emergencyNumbers;
    try {
      _conversationId ??= (await api.post<Map<String, dynamic>>('/assistant/conversations'))['id'] as String;
      final reply = AssistantReply.fromJson(
        await api.post<Map<String, dynamic>>('/assistant/conversations/$_conversationId/messages', body: {'text': text}),
      );
      setState(() => _turns.add(_Turn.assistant(reply)));
    } on ApiException catch (e) {
      if (e.isNetwork) {
        final offline = OfflineRedFlags.detect(text, numbers: emergencyNumbers);
        if (offline != null) {
          setState(() {
            _turns.add(
              _Turn.assistant(
                AssistantReply(
                  kind: 'emergency',
                  text: offline.advice,
                  citations: const [],
                  emergencyNumbers: offline.numbers,
                  offerDoctor: false,
                ),
              ),
            );
          });
          return;
        }
      }
      setState(() => _turns.add(_Turn.failure(e.message)));
    } finally {
      if (mounted) setState(() => _sending = false);
      _scrollToEnd();
    }
  }

  Future<void> _sendFeedback(int messageId, bool helpful) async {
    String? comment;
    if (!helpful) {
      final ctrl = TextEditingController();
      final submitted = await showDialog<String?>(
        context: context,
        builder: (ctx) => AlertDialog(
          title: const Text('Help improve this guidance'),
          content: TextField(
            controller: ctrl,
            maxLines: 3,
            maxLength: 400,
            decoration: const InputDecoration(hintText: 'What was missing or unclear? (optional)'),
          ),
          actions: [
            TextButton(onPressed: () => Navigator.pop(ctx, null), child: const Text('Skip')),
            FilledButton(onPressed: () => Navigator.pop(ctx, ctrl.text.trim()), child: const Text('Send feedback')),
          ],
        ),
      );
      ctrl.dispose();
      comment = (submitted == null || submitted.isEmpty) ? null : submitted;
    }
    try {
      await ref.read(apiClientProvider).post<void>(
        '/assistant/messages/$messageId/feedback',
        body: {'helpful': helpful, 'comment': ?comment},
      );
      if (mounted) {
        setState(() => _feedbackByMsg[messageId] = helpful);
        showMessage(context, 'Feedback recorded for clinical review.');
      }
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    }
  }

  void _scrollToEnd() => WidgetsBinding.instance.addPostFrameCallback((_) {
    if (_scroll.hasClients) _scroll.animateTo(_scroll.position.maxScrollExtent, duration: const Duration(milliseconds: 250), curve: Curves.easeOut);
  });

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final cfg = ref.watch(activePublicConfigProvider);
    final emergencyLabel = cfg.emergencyNumbers.isEmpty ? '112' : cfg.emergencyNumbers.join(' or ');
    return Scaffold(
      appBar: KoraAppBar(
        title: '${AppConfig.brandName} Assistant',
        showBack: false,
        action: _turns.isEmpty ? null : Icons.refresh_rounded,
        actionTooltip: 'New chat',
        onAction: _turns.isEmpty ? null : _resetChat,
      ),
      body: Column(
        children: [
          Expanded(
            child: ListView(
              controller: _scroll,
              padding: const EdgeInsets.all(16),
              children: [
                Padding(
            padding: const EdgeInsets.only(bottom: 12),
            child: Container(
              padding: const EdgeInsets.all(14),
              decoration: BoxDecoration(color: c.primarySoft, borderRadius: BorderRadius.circular(20)),
              child: Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Padding(padding: const EdgeInsets.only(top: 1), child: KoraIcon(KoraIcons.shield, size: 18, color: c.ink)),
                  const SizedBox(width: 10),
                  Expanded(
                    child: Text(
                      'General health information from clinician-approved sources. Not a diagnosis and never a prescription. In an emergency call $emergencyLabel.',
                      style: TextStyle(color: c.ink, fontSize: 12.5, height: 1.35),
                    ),
                  ),
                ],
              ),
            ),
          ),
                const _Bubble(
                  user: false,
                  child: Text(
                    'Hello! I can explain medicines, side effects and symptoms, and help you decide when to see a doctor. What is on your mind?',
                  ),
                ),
                if (_turns.isEmpty)
                  Wrap(
                    spacing: 8,
                    runSpacing: 8,
                    children: [
                      for (final s in const [
                        'Can I take ibuprofen with amlodipine?',
                        'Malaria or typhoid: how do I tell?',
                        'What are the side effects of metformin?',
                      ])
                        KoraChip(label: s, selected: false, onTap: () => _send(s)),
                    ],
                  ),
                for (final t in _turns) _render(t),
                if (_sending)
                  const Padding(
                    padding: EdgeInsets.all(12),
                    child: Align(
                      alignment: Alignment.centerLeft,
                      child: SizedBox.square(dimension: 20, child: CircularProgressIndicator(strokeWidth: 2)),
                    ),
                  ),
              ],
            ),
          ),
          SafeArea(
            top: false,
            // On a phone the floating tab bar (84 px, its margin and the 26 px the scan button rises above it) overlays the page, so the composer sits above it.
            minimum: EdgeInsets.fromLTRB(16, 4, 16, MediaQuery.sizeOf(context).width < 600 && MediaQuery.viewInsetsOf(context).bottom == 0 ? 140 : 12),
            child: Container(
              padding: const EdgeInsets.fromLTRB(20, 4, 6, 4),
              decoration: BoxDecoration(color: c.surface, borderRadius: BorderRadius.circular(32)),
              child: Row(
                children: [
                  Expanded(
                    child: TextField(
                      controller: _input,
                      minLines: 1,
                      maxLines: 4,
                      maxLength: 2000,
                      textInputAction: TextInputAction.send,
                      decoration: const InputDecoration(
                        hintText: 'Ask about a medicine or symptom',
                        counterText: '',
                        filled: false,
                        border: InputBorder.none,
                        enabledBorder: InputBorder.none,
                        focusedBorder: InputBorder.none,
                        contentPadding: EdgeInsets.symmetric(vertical: 12),
                      ),
                      onSubmitted: (_) => _send(),
                    ),
                  ),
                  const SizedBox(width: 8),
                  RoundIconButton(svg: KoraIcons.send, tooltip: 'Send', filled: true, onPressed: _sending ? null : _send),
                ],
              ),
            ),
          ),
        ],
      ),
    );
  }

  Widget _render(_Turn t) {
    final c = context.colors;
    if (t.isUser) {
      return _Bubble(
        user: true,
        child: Text(t.text, style: TextStyle(color: c.onInk)),
      );
    }
    if (t.failed != null) {
      return _Bubble(
        user: false,
        child: Text(t.failed!, style: TextStyle(color: c.danger)),
      );
    }
    final r = t.reply!;
    if (r.isEmergency) {
      return Container(
        margin: const EdgeInsets.only(bottom: 12),
        padding: const EdgeInsets.all(16),
        decoration: BoxDecoration(color: c.dangerSoft, borderRadius: BorderRadius.circular(24)),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Icon(Icons.warning_amber_rounded, color: c.danger),
                const SizedBox(width: 8),
                Text(
                  'This could be an emergency',
                  style: TextStyle(color: c.danger, fontWeight: FontWeight.w700),
                ),
              ],
            ),
            const SizedBox(height: 8),
            Text(r.text),
            const SizedBox(height: 10),
            Wrap(
              spacing: 8,
              children: [
                for (final n in r.emergencyNumbers)
                  ActionChip(
                    avatar: const Icon(Icons.call, size: 18),
                    label: Text(n, style: const TextStyle(fontWeight: FontWeight.w800)),
                    onPressed: () async {
                      final called = await launchUrl(Uri(scheme: 'tel', path: n)).catchError((_) => false);
                      if (called) return;
                      await Clipboard.setData(ClipboardData(text: n));
                      if (mounted) showMessage(context, 'Copied $n. Dial it now.');
                    },
                  ),
              ],
            ),
          ],
        ),
      );
    }
    return _Bubble(
      user: false,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(r.text),
          if (r.citations.isNotEmpty) ...[
            const SizedBox(height: 8),
            Wrap(spacing: 6, runSpacing: 6, children: [for (final s in r.citations) StatusPill('${s.title} · ${s.source}')]),
          ],
          if (r.offerDoctor) ...[
            const SizedBox(height: 10),
            OutlinedButton.icon(
              icon: const Icon(Icons.medical_services_outlined),
              label: const Text('Talk to a doctor'),
              onPressed: () => context.push('/doctors'),
            ),
          ],
          if (r.messageId != null) ...[
            const SizedBox(height: 8),
            Row(
              children: [
                Text('Helpful?', style: TextStyle(color: c.muted, fontSize: 12)),
                const SizedBox(width: 6),
                IconButton(
                  key: Key('feedback-up-${r.messageId}'),
                  tooltip: 'Helpful',
                  visualDensity: VisualDensity.compact,
                  icon: Icon(
                    _feedbackByMsg[r.messageId!] == true ? Icons.thumb_up_rounded : Icons.thumb_up_outlined,
                    size: 18,
                    color: _feedbackByMsg[r.messageId!] == true ? c.primary : c.muted,
                  ),
                  onPressed: () => _sendFeedback(r.messageId!, true),
                ),
                IconButton(
                  key: Key('feedback-down-${r.messageId}'),
                  tooltip: 'Report issue or unhelpful answer',
                  visualDensity: VisualDensity.compact,
                  icon: Icon(
                    _feedbackByMsg[r.messageId!] == false ? Icons.thumb_down_rounded : Icons.thumb_down_outlined,
                    size: 18,
                    color: _feedbackByMsg[r.messageId!] == false ? c.danger : c.muted,
                  ),
                  onPressed: () => _sendFeedback(r.messageId!, false),
                ),
              ],
            ),
          ],
        ],
      ),
    );
  }
}

class _Bubble extends StatelessWidget {
  const _Bubble({required this.user, required this.child});
  final bool user;
  final Widget child;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Align(
      alignment: user ? Alignment.centerRight : Alignment.centerLeft,
      child: Container(
        constraints: const BoxConstraints(maxWidth: 560),
        margin: const EdgeInsets.only(bottom: 12),
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
        decoration: BoxDecoration(
          color: user ? c.ink : c.surface,
          borderRadius: BorderRadius.only(
            topLeft: const Radius.circular(22),
            topRight: const Radius.circular(22),
            bottomLeft: Radius.circular(user ? 22 : 8),
            bottomRight: Radius.circular(user ? 8 : 22),
          ),
        ),
        child: child,
      ),
    );
  }
}
