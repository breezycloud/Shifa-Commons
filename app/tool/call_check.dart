// A page for checking the built-in video call for real, between two browsers, without signing in by hand:
//   ?token=<access token>&consult=<id>&peer=<name>
// It joins the consult's call straight away and writes the call's state into the page title, where a script
// (docs/uat/video_call_check.mjs) can read it. Development only: never part of a released app.
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:healthmarket/core/api/api_client.dart';
import 'package:healthmarket/core/api/api_error.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/core/call/call_controller.dart';
import 'package:healthmarket/core/call/call_screen.dart';
import 'package:healthmarket/core/call/webrtc_call.dart';
import 'package:healthmarket/core/realtime/hub_client.dart';

class _Fixed extends TokenStore {
  _Fixed(this._tokens);
  Tokens? _tokens;
  @override
  Future<Tokens?> read() async => _tokens;
  @override
  Future<void> write(Tokens tokens) async => _tokens = tokens;
  @override
  Future<void> clear() async => _tokens = null;
}

void _title(String text) => SystemChrome.setApplicationSwitcherDescription(ApplicationSwitcherDescription(label: text));

void main() {
  final q = Uri.base.queryParameters;
  runApp(
    ProviderScope(
      overrides: [
        tokenStoreProvider.overrideWithValue(_Fixed(Tokens(q['token'] ?? '', ''))),
        callControllerFactoryProvider.overrideWith(
          (ref) => (CallSetup setup) {
            final forced = CallSetup(consultId: setup.consultId, role: setup.role, iceServers: setup.iceServers, maxVideoKbps: setup.maxVideoKbps, relay: setup.relay, peerName: setup.peerName, forceRelay: q['relay'] == 'only');
            final call = WebRtcCall(forced, ref.read(hubClientProvider));
            call.addListener(() {
              final s = call.state;
              _title('call|${s.phase.name}|${s.quality.name}|remoteVideo=${s.remoteVideo}|bytes=${s.bytes}|kbps=${s.step.kbps}|left=${s.peerLeft}|mode=${s.mode.name}|mic=${s.hasMic}|cam=${s.hasCamera}');
            });
            return call;
          },
        ),
      ],
      child: MaterialApp(debugShowCheckedModeBanner: false, home: _Start(consult: q['consult'] ?? '', peer: q['peer'] ?? 'Peer')),
    ),
  );
}

class _Start extends ConsumerStatefulWidget {
  const _Start({required this.consult, required this.peer});
  final String consult, peer;
  @override
  ConsumerState<_Start> createState() => _StartState();
}

class _StartState extends ConsumerState<_Start> {
  String _note = 'Joining';

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addPostFrameCallback((_) async {
      try {
        await joinVideoCall(context, ref, widget.consult, peerName: widget.peer);
        _title('call|closed');
        if (mounted) setState(() => _note = 'Left the call');
      } on ApiException catch (e) {
        _title('call|error|${e.message}');
        if (mounted) setState(() => _note = e.message);
      }
    });
  }

  @override
  Widget build(BuildContext context) => Scaffold(body: Center(child: Text(_note)));
}
