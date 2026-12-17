import '../../core/widgets/kora_bar.dart';
import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'consult_providers.dart';

/// The patient's chat with the doctor.
class ConsultChatScreen extends ConsumerWidget {
  const ConsultChatScreen({super.key, required this.consultId});
  final String consultId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final consult = ref.watch(consultProvider(consultId)).value;
    final canWrite =
        consult != null && (consult.status == 'confirmed' || consult.status == 'in_progress') && !DateTime.now().isBefore(consult.joinOpensAt);
    return ConsultChatView(
      consultId: consultId,
      viewerRole: 'patient',
      peerLabel: 'Doctor',
      title: consult?.doctorName ?? 'Chat',
      canWrite: canWrite,
      closedNote: consult == null
          ? null
          : (consult.upcoming ? 'You can write from ${watTime(consult.joinOpensAt)}.' : 'This consultation has ended.'),
      emptyBody: 'Say hello and describe how you feel. The doctor replies here.',
    );
  }
}

/// Chat for either side of a consult. Messages are stored through the API, pushed live over the consult hub,
/// and re-read every 15 s (after the last id) so nothing is missed if the socket drops.
/// [viewerRole] is 'patient' or 'doctor'; the caller says whether writing is open and why not.
class ConsultChatView extends ConsumerStatefulWidget {
  const ConsultChatView({
    super.key,
    required this.consultId,
    required this.viewerRole,
    required this.peerLabel,
    required this.title,
    required this.canWrite,
    this.closedNote,
    this.emptyBody = 'Nothing has been said yet.',
  });
  final String consultId, viewerRole, peerLabel, title, emptyBody;
  final bool canWrite;
  final String? closedNote;

  @override
  ConsumerState<ConsultChatView> createState() => _ConsultChatViewState();
}

class _ConsultChatViewState extends ConsumerState<ConsultChatView> {
  final _messages = <int, ChatMessage>{};
  final _input = TextEditingController();
  final _scroll = ScrollController();
  Timer? _poll;
  bool _loading = true, _sending = false;
  String? _error;

  int get _lastId => _messages.isEmpty ? 0 : _messages.keys.reduce((a, b) => a > b ? a : b);

  @override
  void initState() {
    super.initState();
    _fetch();
    _poll = Timer.periodic(const Duration(seconds: 15), (_) => _fetch());
  }

  @override
  void dispose() {
    _poll?.cancel();
    _input.dispose();
    _scroll.dispose();
    super.dispose();
  }

  void _add(Iterable<ChatMessage> list) {
    final before = _messages.length;
    for (final m in list) {
      _messages[m.id] = m;
    }
    if (_messages.length != before) {
      setState(() {});
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (_scroll.hasClients) {
          _scroll.animateTo(_scroll.position.maxScrollExtent, duration: const Duration(milliseconds: 250), curve: Curves.easeOut);
        }
      });
    }
  }

  Future<void> _fetch() async {
    try {
      final rows = await ref
          .read(apiClientProvider)
          .get<List<dynamic>>('/consults/${widget.consultId}/messages', query: {if (_lastId > 0) 'after': _lastId});
      _add([for (final r in rows) ChatMessage.fromJson(r as Json)]);
      if (_error != null) setState(() => _error = null);
    } on ApiException catch (e) {
      if (mounted) setState(() => _error = e.message);
    } finally {
      if (mounted && _loading) setState(() => _loading = false);
    }
  }

  Future<void> _send() async {
    final body = _input.text.trim();
    if (body.isEmpty || _sending) return;
    setState(() => _sending = true);
    try {
      final sent = await ref.read(apiClientProvider).post<Map<String, dynamic>>('/consults/${widget.consultId}/messages', body: {'body': body});
      _input.clear();
      _add([ChatMessage.fromJson(sent)]);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _sending = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    ref.listen(consultLiveProvider(widget.consultId), (_, next) {
      if (next.value case final m?) _add([m]);
    });
    final sorted = _messages.values.toList()..sort((a, b) => a.id.compareTo(b.id));

    return Scaffold(
      appBar: KoraAppBar(title: widget.title),
      body: SafeArea(
        child: Center(
          child: ConstrainedBox(
            constraints: const BoxConstraints(maxWidth: 720),
            child: Column(
              children: [
                if (_error != null)
                  Container(
                    width: double.infinity,
                    color: c.dangerSoft,
                    padding: const EdgeInsets.all(10),
                    child: Text(_error!, style: TextStyle(color: c.danger)),
                  ),
                Expanded(
                  child: _loading
                      ? const LoadingView()
                      : sorted.isEmpty
                      ? MessageView(icon: Icons.forum_outlined, title: 'No messages yet', body: widget.emptyBody)
                      : ListView.builder(
                          controller: _scroll,
                          padding: const EdgeInsets.fromLTRB(16, 12, 16, 12),
                          itemCount: sorted.length,
                          itemBuilder: (_, i) => _MessageBubble(message: sorted[i], viewerRole: widget.viewerRole, peerLabel: widget.peerLabel),
                        ),
                ),
                if (widget.canWrite)
                  Padding(
                    padding: const EdgeInsets.fromLTRB(12, 4, 12, 12),
                    child: Row(
                      crossAxisAlignment: CrossAxisAlignment.end,
                      children: [
                        Expanded(
                          child: TextField(
                            controller: _input,
                            minLines: 1,
                            maxLines: 5,
                            maxLength: 4000,
                            textInputAction: TextInputAction.send,
                            onSubmitted: (_) => _send(),
                            decoration: const InputDecoration(hintText: 'Message', counterText: ''),
                          ),
                        ),
                        const SizedBox(width: 8),
                        IconButton.filled(tooltip: 'Send', onPressed: _sending ? null : _send, icon: const Icon(Icons.arrow_upward_rounded)),
                      ],
                    ),
                  )
                else if (widget.closedNote != null)
                  Padding(
                    padding: const EdgeInsets.all(16),
                    child: Text(widget.closedNote!, style: TextStyle(color: c.muted)),
                  ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

class _MessageBubble extends StatelessWidget {
  const _MessageBubble({required this.message, required this.viewerRole, required this.peerLabel});
  final ChatMessage message;
  final String viewerRole, peerLabel;

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final mine = message.senderRole == viewerRole;
    return Align(
      alignment: mine ? Alignment.centerRight : Alignment.centerLeft,
      child: Container(
        constraints: const BoxConstraints(maxWidth: 520),
        margin: const EdgeInsets.symmetric(vertical: 4),
        padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 10),
        decoration: BoxDecoration(
          color: mine ? c.ink : c.surface,
          borderRadius: BorderRadius.only(
            topLeft: const Radius.circular(18),
            topRight: const Radius.circular(18),
            bottomLeft: Radius.circular(mine ? 18 : 4),
            bottomRight: Radius.circular(mine ? 4 : 18),
          ),
        ),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            if (!mine)
              Text(
                peerLabel,
                style: TextStyle(color: c.primary, fontSize: 12, fontWeight: FontWeight.w700),
              ),
            Text(message.body, style: TextStyle(color: mine ? c.onInk : c.ink)),
            const SizedBox(height: 2),
            Text(watTime(message.createdAt), style: TextStyle(color: mine ? c.onInk.withValues(alpha: 0.7) : c.muted, fontSize: 11)),
          ],
        ),
      ),
    );
  }
}
