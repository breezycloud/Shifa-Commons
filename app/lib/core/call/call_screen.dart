import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:url_launcher/url_launcher.dart';

import '../api/api_client.dart';
import '../public_config.dart';
import 'call_controller.dart';
import 'call_policy.dart';
import 'webrtc_call.dart';

/// Joins a consult's video call on whichever service the platform runs it on: the built-in call opens inside
/// the app; Daily opens its own call page. [peerName] is who is on the other end.
Future<void> joinVideoCall(BuildContext context, WidgetRef ref, String consultId, {required String peerName}) async {
  final access = await ref.read(apiClientProvider).post<Map<String, dynamic>>('/consults/$consultId/video');
  if (access['provider'] == 'builtin') {
    if (!context.mounted) return;
    final lowData = ref.read(lowDataModeProvider);
    final effective = Map<String, dynamic>.from(access);
    if (lowData) {
      final cap = (effective['maxVideoKbps'] as num?)?.toInt() ?? 500;
      effective['maxVideoKbps'] = cap > 220 ? 220 : cap;
    }
    final setup = CallSetup.fromAccess(consultId, effective, peerName: peerName);
    await Navigator.of(context, rootNavigator: true).push(MaterialPageRoute<void>(fullscreenDialog: true, builder: (_) => CallScreen(setup: setup)));
    return;
  }
  // Daily's hosted call page takes the personal meeting token as ?t=.
  final room = Uri.parse(access['roomUrl'] as String);
  await launchUrl(room.replace(queryParameters: {...room.queryParameters, 't': access['token'] as String}), mode: LaunchMode.externalApplication);
}

const _ink = Color(0xFF0E1513), _panel = Color(0xFF1B2623), _line = Color(0x33FFFFFF);
const _good = Color(0xFF5BD6A4), _fair = Color(0xFFF2C14E), _poor = Color(0xFFFF7A6B), _end = Color(0xFFE5484D);

/// The built-in video call. Dark whatever the app's theme: the faces are the content.
class CallScreen extends ConsumerStatefulWidget {
  const CallScreen({super.key, required this.setup});
  final CallSetup setup;

  @override
  ConsumerState<CallScreen> createState() => _CallScreenState();
}

class _CallScreenState extends ConsumerState<CallScreen> {
  late final CallController _call;

  @override
  void initState() {
    super.initState();
    _call = ref.read(callControllerFactoryProvider)(widget.setup)..addListener(_changed);
    _call.start();
  }

  void _changed() {
    if (mounted) setState(() {});
  }

  @override
  void dispose() {
    _call.removeListener(_changed);
    _call.dispose();
    super.dispose();
  }

  Future<void> _leave() async {
    await _call.hangUp();
    if (mounted) Navigator.of(context).pop();
  }

  Future<void> _confirmLeave() async {
    final s = _call.state;
    if (s.phase != CallPhase.live && s.phase != CallPhase.reconnecting) return _leave();
    final sure = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: const Text('Leave the call?'),
        content: const Text('You can join again while the consult is open.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Stay')),
          TextButton(key: const Key('call-leave-confirm'), onPressed: () => Navigator.pop(ctx, true), child: const Text('Leave')),
        ],
      ),
    );
    if (sure == true) await _leave();
  }

  void _pickMode() {
    final cap = widget.setup.maxVideoKbps;
    final best = videoLadder.lastWhere((v) => v.kbps <= cap, orElse: () => videoLadder[1]).kbps;
    final saver = cap < saverKbps ? cap : saverKbps;
    showModalBottomSheet<void>(
      context: context,
      backgroundColor: _panel,
      showDragHandle: true,
      builder: (ctx) => SafeArea(
        child: Padding(
          padding: const EdgeInsets.fromLTRB(8, 0, 8, 16),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              const Padding(
                padding: EdgeInsets.fromLTRB(16, 0, 16, 8),
                child: Text('Data use', style: TextStyle(color: Colors.white, fontSize: 18, fontWeight: FontWeight.w700)),
              ),
              for (final (mode, title, about) in [
                (CallMode.auto, 'Automatic', 'Best picture your network can carry. Up to about ${megabytesPerTenMinutes(best).round()} MB in 10 minutes.'),
                (CallMode.saver, 'Data saver', 'A small picture. About ${megabytesPerTenMinutes(saver).round()} MB in 10 minutes.'),
                (CallMode.audioOnly, 'Sound only', 'You send no picture. About ${megabytesPerTenMinutes(0).round()} MB in 10 minutes.'),
              ])
                ListTile(
                  key: Key('call-mode-${mode.name}'),
                  onTap: () {
                    _call.setMode(mode);
                    Navigator.pop(ctx);
                  },
                  leading: Icon(_call.state.mode == mode ? Icons.radio_button_checked_rounded : Icons.radio_button_off_rounded, color: _call.state.mode == mode ? _good : Colors.white54),
                  title: Text(title, style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w600)),
                  subtitle: Text(about, style: const TextStyle(color: Colors.white70)),
                ),
            ],
          ),
        ),
      ),
    );
  }

  /// One line that says what is going on, in the person's words.
  (String, Color) _status(CallState s) {
    final who = widget.setup.peerName;
    return switch (s.phase) {
      CallPhase.starting => ('Opening your camera and microphone', Colors.white70),
      CallPhase.waiting => (s.peerLeft ? '$who left the call. You can wait here.' : 'Waiting for $who to join', Colors.white70),
      CallPhase.connecting => ('Connecting you to $who', Colors.white70),
      CallPhase.reconnecting => ('Connection lost. Reconnecting', _fair),
      CallPhase.ended => ('Call ended', Colors.white70),
      CallPhase.failed => (s.error ?? 'The call could not start.', _poor),
      CallPhase.live when s.pausedByNetwork => ('Weak network: your picture is paused to keep the sound clear', _poor),
      CallPhase.live when s.quality == CallQuality.poor => ('Weak network: picture lowered', _poor),
      CallPhase.live when s.quality == CallQuality.fair => ('Fair connection', _fair),
      CallPhase.live => ('Good connection', _good),
    };
  }

  @override
  Widget build(BuildContext context) {
    final s = _call.state;
    final (status, tone) = _status(s);
    final live = s.phase == CallPhase.live || s.phase == CallPhase.reconnecting;
    final showRemote = live && s.remoteVideo;
    final showLocal = s.hasCamera && s.cameraOn && s.phase != CallPhase.failed && s.phase != CallPhase.ended;
    final sendingPicture = showLocal && !s.step.audioOnly;

    return PopScope(
      canPop: false,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop) _confirmLeave();
      },
      child: AnnotatedRegion<SystemUiOverlayStyle>(
        value: SystemUiOverlayStyle.light,
        child: Scaffold(
          backgroundColor: _ink,
          body: Stack(
            fit: StackFit.expand,
            children: [
              if (showRemote) _call.remoteView() else _Away(name: widget.setup.peerName, note: live && !s.remoteVideo ? 'Sound only' : null, busy: s.phase == CallPhase.starting || s.phase == CallPhase.connecting || s.phase == CallPhase.reconnecting),
              // Keeps the words readable over any picture.
              const IgnorePointer(
                child: DecoratedBox(
                  decoration: BoxDecoration(
                    gradient: LinearGradient(begin: Alignment.topCenter, end: Alignment.bottomCenter, colors: [Color(0xB3000000), Color(0x00000000), Color(0x00000000), Color(0xCC000000)], stops: [0, .22, .68, 1]),
                  ),
                ),
              ),
              SafeArea(
                child: Padding(
                  padding: const EdgeInsets.fromLTRB(16, 12, 16, 16),
                  child: Column(
                    children: [
                      Row(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Expanded(
                            child: Column(
                              crossAxisAlignment: CrossAxisAlignment.start,
                              children: [
                                Text(widget.setup.peerName, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(color: Colors.white, fontSize: 20, fontWeight: FontWeight.w700)),
                                const SizedBox(height: 6),
                                Semantics(
                                  liveRegion: true,
                                  child: Row(
                                    crossAxisAlignment: CrossAxisAlignment.start,
                                    children: [
                                      Padding(padding: const EdgeInsets.only(top: 5), child: Container(width: 8, height: 8, decoration: BoxDecoration(color: tone, shape: BoxShape.circle))),
                                      const SizedBox(width: 8),
                                      Expanded(child: Text(status, key: const Key('call-status'), style: const TextStyle(color: Colors.white, fontSize: 14, height: 1.3))),
                                    ],
                                  ),
                                ),
                                if (live && !s.remoteMicOn)
                                  Padding(padding: const EdgeInsets.only(top: 6), child: Text('${widget.setup.peerName} is muted', style: const TextStyle(color: Colors.white70, fontSize: 13))),
                              ],
                            ),
                          ),
                          if (showLocal) ...[
                            const SizedBox(width: 12),
                            ClipRRect(
                              borderRadius: BorderRadius.circular(16),
                              child: Container(
                                key: const Key('call-self'),
                                width: 96,
                                height: 128,
                                decoration: BoxDecoration(color: _panel, border: Border.all(color: _line), borderRadius: BorderRadius.circular(16)),
                                child: Stack(
                                  fit: StackFit.expand,
                                  children: [
                                    _call.localView(),
                                    if (!sendingPicture)
                                      const ColoredBox(
                                        color: Color(0xB3000000),
                                        child: Center(child: Padding(padding: EdgeInsets.all(6), child: Text('Not sent', textAlign: TextAlign.center, style: TextStyle(color: Colors.white, fontSize: 12)))),
                                      ),
                                  ],
                                ),
                              ),
                            ),
                          ],
                        ],
                      ),
                      const Spacer(),
                      if (!s.hasMic && s.phase != CallPhase.failed)
                        const _Notice('We could not use your microphone, so the other person cannot hear you. Allow the microphone for this app in your phone settings, then join again.')
                      else if (!s.hasCamera && s.phase != CallPhase.failed)
                        const _Notice('We could not use your camera, so you are joining with sound only.'),
                      if (live || s.bytes > 0)
                        Padding(
                          padding: const EdgeInsets.only(bottom: 12),
                          child: Text(
                            '${dataUsed(s.bytes)} used${live && sendingPicture ? ' · sending ${s.step.height}p' : live ? ' · sending sound only' : ''}',
                            key: const Key('call-data-used'),
                            style: const TextStyle(color: Colors.white70, fontSize: 13),
                          ),
                        ),
                      Row(
                        mainAxisAlignment: MainAxisAlignment.spaceEvenly,
                        children: [
                          _Round(key: const Key('call-mic'), icon: s.micOn ? Icons.mic_rounded : Icons.mic_off_rounded, label: s.micOn ? 'Mute' : 'Unmute', off: !s.micOn, onTap: s.hasMic ? _call.toggleMic : null),
                          _Round(key: const Key('call-camera'), icon: s.cameraOn ? Icons.videocam_rounded : Icons.videocam_off_rounded, label: s.cameraOn ? 'Camera off' : 'Camera on', off: !s.cameraOn, onTap: s.hasCamera ? _call.toggleCamera : null),
                          if (s.canSwitchCamera) _Round(key: const Key('call-switch'), icon: Icons.cameraswitch_rounded, label: 'Flip', onTap: s.cameraOn ? _call.switchCamera : null),
                          _Round(key: const Key('call-data'), icon: Icons.data_saver_on_rounded, label: 'Data', off: s.mode != CallMode.auto, onTap: _pickMode),
                          _Round(key: const Key('call-end'), icon: Icons.call_end_rounded, label: 'Leave', color: _end, onTap: _confirmLeave),
                        ],
                      ),
                    ],
                  ),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

/// Shown instead of the other person's picture: before they join, or while they send sound only.
class _Away extends StatelessWidget {
  const _Away({required this.name, this.note, this.busy = false});
  final String name;
  final String? note;
  final bool busy;

  @override
  Widget build(BuildContext context) {
    final words = name.trim().split(RegExp(r'\s+')).where((w) => w.isNotEmpty && w.toLowerCase() != 'dr' && w.toLowerCase() != 'dr.').toList();
    final initials = words.take(2).map((w) => w[0].toUpperCase()).join();
    return ColoredBox(
      color: _ink,
      child: Center(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Stack(
              alignment: Alignment.center,
              children: [
                if (busy) const SizedBox(width: 132, height: 132, child: CircularProgressIndicator(strokeWidth: 2, color: Colors.white38)),
                Container(
                  width: 112,
                  height: 112,
                  alignment: Alignment.center,
                  decoration: const BoxDecoration(color: _panel, shape: BoxShape.circle),
                  child: Text(initials.isEmpty ? '?' : initials, style: const TextStyle(color: Colors.white, fontSize: 36, fontWeight: FontWeight.w700)),
                ),
              ],
            ),
            if (note != null) ...[const SizedBox(height: 16), Text(note!, style: const TextStyle(color: Colors.white70, fontSize: 14))],
          ],
        ),
      ),
    );
  }
}

class _Notice extends StatelessWidget {
  const _Notice(this.text);
  final String text;

  @override
  Widget build(BuildContext context) => Container(
    margin: const EdgeInsets.only(bottom: 12),
    padding: const EdgeInsets.all(12),
    decoration: BoxDecoration(color: _panel, borderRadius: BorderRadius.circular(14), border: Border.all(color: _line)),
    child: Text(text, style: const TextStyle(color: Colors.white, fontSize: 13, height: 1.35)),
  );
}

class _Round extends StatelessWidget {
  const _Round({super.key, required this.icon, required this.label, this.onTap, this.off = false, this.color});
  final IconData icon;
  final String label;
  final VoidCallback? onTap;

  /// Shown filled white: something is switched off or changed from the usual.
  final bool off;
  final Color? color;

  @override
  Widget build(BuildContext context) {
    final bg = color ?? (off ? Colors.white : const Color(0x33FFFFFF));
    final fg = color != null ? Colors.white : (off ? _ink : Colors.white);
    return Opacity(
      opacity: onTap == null ? .4 : 1,
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          Semantics(
            button: true,
            label: label,
            child: Material(
              color: bg,
              shape: const CircleBorder(),
              child: InkWell(
                customBorder: const CircleBorder(),
                onTap: onTap,
                child: SizedBox(width: 56, height: 56, child: Icon(icon, color: fg, size: 26)),
              ),
            ),
          ),
          const SizedBox(height: 6),
          ExcludeSemantics(child: Text(label, style: const TextStyle(color: Colors.white70, fontSize: 12))),
        ],
      ),
    );
  }
}
