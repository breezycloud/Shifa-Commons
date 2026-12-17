import 'dart:async';
import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/core/call/call_controller.dart';
import 'package:healthmarket/core/call/call_policy.dart';
import 'package:healthmarket/core/call/webrtc_call.dart';
import 'package:healthmarket/core/realtime/hub_client.dart';
import 'package:healthmarket/main_doctor.dart';

import 'support/harness.dart';

const _good = NetworkSample(loss: 0, rttMs: 120, availableKbps: 2000);
const _lossy = NetworkSample(loss: 0.15, rttMs: 300, availableKbps: 2000);

/// A call the test drives by hand, in place of the camera, microphone and network.
class ScriptedCall extends CallController {
  ScriptedCall(this.setup);
  @override
  final CallSetup setup;
  @override
  CallState state = const CallState();
  final did = <String>[];

  void put(CallState s) {
    state = s;
    notifyListeners();
  }

  @override
  Future<void> start() async {
    did.add('start');
    put(state.copyWith(phase: CallPhase.waiting));
  }

  @override
  void toggleMic() => put(state.copyWith(micOn: !state.micOn));
  @override
  void toggleCamera() => put(state.copyWith(cameraOn: !state.cameraOn));
  @override
  Future<void> switchCamera() async => did.add('flip');
  @override
  void setMode(CallMode mode) {
    did.add('mode:${mode.name}');
    put(state.copyWith(mode: mode, step: mode == CallMode.audioOnly ? videoLadder[0] : videoLadder[2]));
  }

  @override
  Future<void> hangUp() async => did.add('hangUp');
  @override
  Widget remoteView() => const ColoredBox(key: Key('remote-picture'), color: Colors.teal);
  @override
  Widget localView() => const ColoredBox(color: Colors.blueGrey);
}

class _Link implements SocketLink {
  final sent = <Map<String, dynamic>>[];
  final _in = StreamController<dynamic>();
  @override
  Future<void> get ready async {}
  @override
  Stream<dynamic> get incoming => _in.stream;
  @override
  void send(String data) => sent.addAll(data.split('\u001e').where((r) => r.isNotEmpty).map((r) => jsonDecode(r) as Map<String, dynamic>));
  void push(Map<String, dynamic> m) => _in.add('${jsonEncode(m)}\u001e');
  @override
  Future<void> close() async {}
}

void main() {
  group('data-saving ladder', () {
    test('starts modest, never above the platform cap, and lower in data saver', () {
      expect(BitratePolicy(maxKbps: 500).step.kbps, 250);
      expect(BitratePolicy(maxKbps: 150).step.kbps, 120);
      expect(BitratePolicy(maxKbps: 1500, mode: CallMode.saver).step.kbps, 120);
      expect(BitratePolicy(maxKbps: 500, mode: CallMode.audioOnly).step.audioOnly, isTrue);
    });

    test('steps down after two bad looks in a row, at once when it is severe, down to sound only', () {
      final p = BitratePolicy(maxKbps: 500);
      expect(p.observe(_lossy).kbps, 250); // one bad look could be a blip
      expect(p.observe(_lossy).kbps, 120);
      expect(p.observe(const NetworkSample(loss: 0.4, rttMs: 300)).kbps, 60); // severe: no waiting
      expect(p.observe(const NetworkSample(loss: 0.02, rttMs: 200, availableKbps: 30)).audioOnly, isTrue);
      expect(p.pausedByNetwork, isTrue);
      expect(p.observe(const NetworkSample(loss: 0.5, rttMs: 2000)).audioOnly, isTrue); // nothing lower than sound
    });

    test('a connection that cannot carry the current picture counts as bad, even with no loss yet', () {
      final p = BitratePolicy(maxKbps: 500);
      const thin = NetworkSample(loss: 0, rttMs: 150, availableKbps: 150);
      p.observe(thin);
      expect(p.observe(thin).kbps, 120);
      expect(p.observe(thin).kbps, 120); // 150 carries 120 + sound: it stays
    });

    test('climbs one step only after ten healthy seconds, and only when there is room for the next step', () {
      final p = BitratePolicy(maxKbps: 500);
      for (var i = 0; i < 4; i++) {
        expect(p.observe(_good).kbps, 250);
      }
      expect(p.observe(_good).kbps, 500);
      for (var i = 0; i < 20; i++) {
        expect(p.observe(_good).kbps, 500); // the cap
      }
      final tight = BitratePolicy(maxKbps: 500);
      for (var i = 0; i < 20; i++) {
        expect(tight.observe(const NetworkSample(loss: 0, rttMs: 100, availableKbps: 400)).kbps, 250); // healthy, but 500 would not fit
      }
    });

    test('a climb that had to be undone makes the next climb wait twice as long', () {
      final p = BitratePolicy(maxKbps: 500);
      for (var i = 0; i < 5; i++) {
        p.observe(_good);
      }
      expect(p.step.kbps, 500);
      p.observe(_lossy);
      p.observe(_lossy);
      expect(p.step.kbps, 250);
      for (var i = 0; i < 9; i++) {
        expect(p.observe(_good).kbps, 250);
      }
      expect(p.observe(_good).kbps, 500);
      p.forgive();
      p.observe(_lossy);
      p.observe(_lossy);
      p.forgive();
      for (var i = 0; i < 5; i++) {
        p.observe(_good);
      }
      expect(p.step.kbps, 500);
    });

    test('sound only by choice ignores the network; leaving it starts small and climbs', () {
      final p = BitratePolicy(maxKbps: 500, mode: CallMode.audioOnly);
      for (var i = 0; i < 10; i++) {
        expect(p.observe(_good).audioOnly, isTrue);
      }
      expect(p.pausedByNetwork, isFalse);
      p.setMode(CallMode.auto);
      expect(p.step.kbps, 60);
      p.setMode(CallMode.saver);
      for (var i = 0; i < 30; i++) {
        p.observe(_good);
      }
      expect(p.step.kbps, 120);
    });

    test('what the screen says about data', () {
      expect(dataUsed(850000), '850 KB');
      expect(dataUsed(12400000), '12.4 MB');
      expect(megabytesPerTenMinutes(0).round(), 3);
      expect(megabytesPerTenMinutes(120).round(), 21);
      expect(qualityOf(_good), CallQuality.good);
      expect(qualityOf(_lossy), CallQuality.poor);
      expect(qualityOf(const NetworkSample(loss: 0.05, rttMs: 100)), CallQuality.fair);
    });
  });

  group('sound settings in the session description', () {
    const sdp = 'v=0\r\nm=audio 9 UDP/TLS/RTP/SAVPF 111 0\r\na=rtpmap:111 opus/48000/2\r\na=fmtp:111 minptime=10;useinbandfec=1\r\na=rtpmap:0 PCMU/8000\r\n'
        'm=video 9 UDP/TLS/RTP/SAVPF 96\r\na=rtpmap:96 VP8/90000\r\na=fmtp:96 x=1\r\n';

    test('opus becomes cheap mono speech with silence suppression and loss repair; nothing else changes', () {
      final out = tuneOpus(sdp);
      expect(out, contains('a=fmtp:111 minptime=10;useinbandfec=1;usedtx=1;stereo=0;sprop-stereo=0;maxaveragebitrate=20000'));
      expect(out, contains('a=fmtp:96 x=1'));
      expect(out, contains('a=rtpmap:0 PCMU/8000'));
      expect(out.split('\r\n').length, sdp.split('\r\n').length);
      expect(tuneOpus(out), out); // doing it twice changes nothing
    });

    test('opus with no settings line gets one; a description without opus is left alone', () {
      final bare = sdp.replaceFirst('a=fmtp:111 minptime=10;useinbandfec=1\r\n', '');
      expect(tuneOpus(bare), contains('a=rtpmap:111 opus/48000/2\r\na=fmtp:111 useinbandfec=1;usedtx=1;stereo=0;sprop-stereo=0;maxaveragebitrate=20000'));
      const none = 'v=0\r\nm=audio 9 RTP 0\r\na=rtpmap:0 PCMU/8000\r\n';
      expect(tuneOpus(none), none);
    });
  });

  test('the hub connection hands the call a way to talk back once joined, and every push', () async {
    final link = _Link();
    final hub = HubClient(accessToken: () async => 't', connect: (_) => link, baseUrl: 'http://test');
    final got = <HubEvent>[];
    final sub = hub.events(hub: '/hubs/consult', id: 'c1').listen(got.add);
    await pumpEventQueue();
    link.push({}); // handshake accepted
    await pumpEventQueue();
    expect(link.sent.last['target'], 'Join');
    link.push({'type': 3, 'invocationId': 'join', 'result': null});
    await pumpEventQueue();
    (got.single as HubJoined).invoke('Signal', ['c1', {'type': 'hello'}]);
    expect(link.sent.last, {'type': 1, 'target': 'Signal', 'arguments': ['c1', {'type': 'hello'}]});
    link.push({'type': 1, 'target': 'signal', 'arguments': [{'from': 'doctor', 'data': {'type': 'ready'}}]});
    await pumpEventQueue();
    final m = got.last as HubMessage;
    expect((m.target, (m.payload['data'] as Map)['type']), ('signal', 'ready'));
    await sub.cancel();
  });

  group('the call screen', () {
    late ScriptedCall call;
    final access = {
      'provider': 'builtin',
      'roomUrl': null,
      'token': null,
      'expiresAt': '2030-01-01T00:00:00Z',
      'call': {
        'role': 'doctor',
        'maxVideoKbps': 500,
        'relay': true,
        'iceServers': [
          {'urls': ['stun:stun.example.com:3478']},
          {'urls': ['turn:turn.example.com:3478'], 'username': '1:u', 'credential': 'pw'},
        ],
      },
    };

    Future<void> open(WidgetTester tester) async {
      await pumpApp(
        tester,
        size: const Size(390, 844),
        tokens: const Tokens('a', 'r'),
        app: const DoctorApp(),
        overrides: [callControllerFactoryProvider.overrideWithValue((setup) => call = ScriptedCall(setup))],
        extra: {
          'GET /partner/doctors/mine': (200, [
            {'id': 'd1', 'fullName': 'Dr. Dev One', 'specialty': 'General Practice', 'status': 'active', 'feeKobo': 800000, 'mdcnVerified': true, 'roles': ['doctor']},
          ]),
          'GET /partner/doctors/d1/consults': (200, [
            {
              'id': 'c1',
              'patientId': 'p1',
              'patientName': 'Amina Bello',
              'startsAt': DateTime.now().toUtc().add(const Duration(minutes: 5)).toIso8601String(),
              'endsAt': DateTime.now().toUtc().add(const Duration(minutes: 35)).toIso8601String(),
              'mode': 'video',
              'status': 'in_progress',
              'reason': 'Cough',
              'notes': null,
            },
          ]),
          'POST /consults/c1/video': (200, access),
        },
      );
      await tester.tap(find.text('Amina Bello'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Join video call'));
      await tester.pumpAndSettle();
    }

    String status(WidgetTester tester) => tester.widget<Text>(find.byKey(const Key('call-status'))).data!;

    testWidgets('joining a built-in call opens it in the app with what the API handed over, and says who is awaited', (tester) async {
      await open(tester);
      expect(call.did, ['start']);
      expect((call.setup.role, call.setup.maxVideoKbps, call.setup.relay, call.setup.peerName), ('doctor', 500, true, 'Amina Bello'));
      expect(call.setup.iceServers.last, {'urls': ['turn:turn.example.com:3478'], 'username': '1:u', 'credential': 'pw'});
      expect(status(tester), 'Waiting for Amina Bello to join');
      expect(find.text('AB'), findsOneWidget); // initials while there is no picture
      expect(find.byKey(const Key('remote-picture')), findsNothing);
    });

    testWidgets('it says plainly what the network is doing, and what the call has used', (tester) async {
      await open(tester);
      call.put(call.state.copyWith(phase: CallPhase.live, remoteVideo: true, bytes: 3400000, step: videoLadder[3]));
      await tester.pump();
      expect(status(tester), 'Good connection');
      expect(find.byKey(const Key('remote-picture')), findsOneWidget);
      expect(find.text('3.4 MB used · sending 360p'), findsOneWidget);

      call.put(call.state.copyWith(quality: CallQuality.poor, step: videoLadder[1]));
      await tester.pump();
      expect(status(tester), 'Weak network: picture lowered');

      call.put(call.state.copyWith(pausedByNetwork: true, step: videoLadder[0], remoteVideo: false, remoteMicOn: false));
      await tester.pump();
      expect(status(tester), 'Weak network: your picture is paused to keep the sound clear');
      expect(find.text('Not sent'), findsOneWidget);
      expect(find.text('Sound only'), findsOneWidget); // the other person sends no picture
      expect(find.text('Amina Bello is muted'), findsOneWidget);
      expect(find.textContaining('sending sound only'), findsOneWidget);

      call.put(call.state.copyWith(phase: CallPhase.reconnecting));
      await tester.pump();
      expect(status(tester), 'Connection lost. Reconnecting');

      call.put(call.state.copyWith(phase: CallPhase.waiting, peerLeft: true));
      await tester.pump();
      expect(status(tester), 'Amina Bello left the call. You can wait here.');
    });

    testWidgets('mute, camera and the data choices work; leaving a live call asks first', (tester) async {
      await open(tester);
      call.put(call.state.copyWith(phase: CallPhase.live, remoteVideo: true));
      await tester.pump();

      await tester.tap(find.byKey(const Key('call-mic')));
      await tester.pump();
      expect(find.text('Unmute'), findsOneWidget);
      await tester.tap(find.byKey(const Key('call-camera')));
      await tester.pump();
      expect(find.text('Camera on'), findsOneWidget);
      expect(find.byKey(const Key('call-self')), findsNothing);
      expect(find.byKey(const Key('call-switch')), findsNothing); // one camera: nothing to flip to

      await tester.tap(find.byKey(const Key('call-data')));
      await tester.pumpAndSettle();
      expect(find.text('Best picture your network can carry. Up to about 78 MB in 10 minutes.'), findsOneWidget);
      expect(find.text('A small picture. About 21 MB in 10 minutes.'), findsOneWidget);
      expect(find.text('You send no picture. About 3 MB in 10 minutes.'), findsOneWidget);
      await tester.tap(find.byKey(const Key('call-mode-saver')));
      await tester.pumpAndSettle();
      expect(call.did, contains('mode:saver'));

      await tester.tap(find.byKey(const Key('call-end')));
      await tester.pumpAndSettle();
      expect(find.text('Leave the call?'), findsOneWidget);
      await tester.tap(find.text('Stay'));
      await tester.pumpAndSettle();
      expect(call.did, isNot(contains('hangUp')));
      await tester.tap(find.byKey(const Key('call-end')));
      await tester.pumpAndSettle();
      await tester.tap(find.byKey(const Key('call-leave-confirm')));
      await tester.pumpAndSettle();
      expect(call.did, contains('hangUp'));
      expect(find.text('Join video call'), findsOneWidget); // back on the consult
    });

    testWidgets('no microphone or camera is said, with what to do', (tester) async {
      await open(tester);
      call.put(call.state.copyWith(hasCamera: false, cameraOn: false));
      await tester.pump();
      expect(find.textContaining('joining with sound only'), findsOneWidget);
      call.put(call.state.copyWith(hasMic: false, micOn: false));
      await tester.pump();
      expect(find.textContaining('the other person cannot hear you'), findsOneWidget);
      call.put(call.state.copyWith(phase: CallPhase.failed, error: 'We could not open the call for this consult.'));
      await tester.pump();
      expect(status(tester), 'We could not open the call for this consult.');
    });
  });
}
