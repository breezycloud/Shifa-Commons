import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_webrtc/flutter_webrtc.dart';
import 'package:wakelock_plus/wakelock_plus.dart';

import '../realtime/hub_client.dart';
import 'call_controller.dart';
import 'call_policy.dart';

/// Makes the call for a consult. Tests override this with a scripted call.
final callControllerFactoryProvider = Provider<CallController Function(CallSetup)>((ref) => (setup) => WebRtcCall(setup, ref.read(hubClientProvider)));

/// The built-in video call: sound and picture go straight between the two apps (WebRTC, encrypted end to
/// end between them; through the platform's relay only when no direct path exists). The API's consult hub
/// only carries the few set-up messages. Everything here is tuned for weak, metered mobile networks:
///  * sound is mono speech at about 20 kbps with silence suppression and packet-loss repair;
///  * the picture starts small and follows the network up and down a ladder ([BitratePolicy]), and is
///    switched off, keeping the sound, when the network cannot carry it;
///  * a dropped path (Wi-Fi to mobile data, a tunnel) is re-found without leaving the call.
///
/// Set-up messages, via Signal(consultId, {...}) on /hubs/consult:
///   hello      I have (re)joined. The doctor's app answers by proposing the connection.
///   ready      Answer to hello from someone already there.
///   offer / answer / candidate   The WebRTC exchange. Only the doctor's app makes offers. `gen` numbers the
///              connection they belong to, so late messages about an old one are ignored.
///   restart    The patient's app asks the doctor's to find a new path.
///   state      {video, mic}: what this side is sending, so the other screen can say so.
///   bye        I left on purpose.   gone (from the server): my connection dropped.
class WebRtcCall extends CallController {
  WebRtcCall(this.setup, this._hub) : _policy = BitratePolicy(maxKbps: setup.maxVideoKbps);

  @override
  final CallSetup setup;
  final HubClient _hub;
  final BitratePolicy _policy;

  CallState _state = const CallState();
  @override
  CallState get state => _state;

  final _local = RTCVideoRenderer(), _remote = RTCVideoRenderer();
  MediaStream? _media;
  RTCPeerConnection? _pc;
  RTCRtpSender? _videoSender, _audioSender;
  StreamSubscription<HubEvent>? _events;
  void Function(String, List<Object?>)? _invoke;
  Timer? _statsTimer, _restartTimer;
  Future<void> _queue = Future.value();
  final _pending = <Map<String, dynamic>>[];

  bool get _doctor => setup.role == 'doctor';
  int _gen = 0;
  bool _offered = false, _remoteSet = false, _closed = false, _peerHere = false;
  int _bytesBefore = 0, _bytesNow = 0;
  int _healthy = 0;
  VideoStep? _applied;
  bool? _toldVideo, _toldMic;

  void _set(CallState s) {
    if (_closed) return;
    _state = s;
    notifyListeners();
  }

  @override
  Widget remoteView() => RTCVideoView(_remote, objectFit: RTCVideoViewObjectFit.RTCVideoViewObjectFitCover);
  @override
  Widget localView() => RTCVideoView(_local, mirror: true, objectFit: RTCVideoViewObjectFit.RTCVideoViewObjectFitCover);

  @override
  Future<void> start() async {
    await _local.initialize();
    await _remote.initialize();
    await _openMedia();
    if (_closed) return;
    unawaited(WakelockPlus.enable().catchError((_) {}));
    if (!kIsWeb) unawaited(Helper.setSpeakerphoneOn(true).catchError((_) {}));
    _set(_state.copyWith(phase: CallPhase.waiting, step: _policy.step));
    _events = _hub.events(hub: '/hubs/consult', id: setup.consultId).listen(_onHub, onError: (Object e) {
      _set(_state.copyWith(phase: CallPhase.failed, error: 'We could not open the call for this consult.'));
    });
    _statsTimer = Timer.periodic(const Duration(seconds: 2), (_) => _look());
  }

  /// Camera and microphone; then microphone alone; then neither (the person can still see and hear).
  Future<void> _openMedia() async {
    const audio = {'echoCancellation': true, 'noiseSuppression': true, 'autoGainControl': true};
    const video = {
      'facingMode': 'user',
      'width': {'ideal': captureWidth},
      'height': {'ideal': captureHeight},
      'frameRate': {'ideal': captureFps},
    };
    try {
      _media = await navigator.mediaDevices.getUserMedia({'audio': audio, 'video': video});
    } catch (_) {
      try {
        _media = await navigator.mediaDevices.getUserMedia({'audio': audio, 'video': false});
        _state = _state.copyWith(hasCamera: false, cameraOn: false);
      } catch (_) {
        _state = _state.copyWith(hasCamera: false, cameraOn: false, hasMic: false, micOn: false);
      }
    }
    if (_closed) return _stopMedia();
    if (_media != null && _media!.getVideoTracks().isNotEmpty) {
      _local.srcObject = _media;
      if (!kIsWeb) {
        try {
          _state = _state.copyWith(canSwitchCamera: (await Helper.cameras).length > 1);
        } catch (_) {}
      }
    }
  }

  void _stopMedia() {
    for (final t in _media?.getTracks() ?? <MediaStreamTrack>[]) {
      t.stop();
    }
    _media?.dispose();
    _media = null;
  }

  void _send(Map<String, Object?> data) => _invoke?.call('Signal', [setup.consultId, data]);

  void _onHub(HubEvent e) {
    switch (e) {
      case HubJoined(:final invoke):
        _invoke = invoke;
        // First time, or back after the connection to the API dropped while the call itself was not up.
        if (_state.phase != CallPhase.live) _send({'type': 'hello'});
      case HubLost():
        _invoke = null;
      case HubMessage(:final target, :final payload) when target == 'signal':
        final data = payload['data'];
        if (data is Map<String, dynamic>) _queue = _queue.then((_) => _onSignal(data)).catchError((Object _) {});
      case HubMessage():
        break;
    }
  }

  Future<void> _onSignal(Map<String, dynamic> m) async {
    if (_closed) return;
    switch (m['type']) {
      case 'hello':
        _peerArrived();
        _send({'type': 'ready'});
        if (_doctor) {
          await _build();
          await _offer();
        }
      case 'ready':
        _peerArrived();
        if (_doctor && !_offered) {
          await _build();
          await _offer();
        }
      case 'offer' when !_doctor:
        _peerArrived();
        final gen = (m['gen'] as num).toInt();
        if (gen != _gen || _pc == null) {
          _gen = gen;
          await _build(keepGen: true);
        }
        await _pc!.setRemoteDescription(RTCSessionDescription(m['sdp'] as String, 'offer'));
        _remoteSet = true;
        final answer = await _pc!.createAnswer();
        final sdp = tuneOpus(answer.sdp!);
        await _pc!.setLocalDescription(RTCSessionDescription(sdp, 'answer'));
        _send({'type': 'answer', 'sdp': sdp, 'gen': _gen});
        await _drainCandidates();
        await _applyStep(force: true);
        _tell(force: true);
      case 'answer' when _doctor && m['gen'] == _gen && _pc != null:
        await _pc!.setRemoteDescription(RTCSessionDescription(m['sdp'] as String, 'answer'));
        _remoteSet = true;
        await _drainCandidates();
        await _applyStep(force: true);
        _tell(force: true);
      case 'candidate':
        _pending.add(m);
        if (_remoteSet) await _drainCandidates();
      case 'restart' when _doctor:
        await _offer(iceRestart: true);
      case 'state':
        _set(_state.copyWith(remoteVideo: m['video'] == true, remoteMicOn: m['mic'] != false));
      case 'bye' || 'gone':
        _peerHere = false;
        _offered = false;
        _restartTimer?.cancel();
        await _dropPeer();
        _set(_state.copyWith(phase: CallPhase.waiting, peerLeft: true, remoteVideo: false));
    }
  }

  void _peerArrived() {
    _peerHere = true;
    if (_state.phase == CallPhase.waiting) _set(_state.copyWith(phase: CallPhase.connecting, peerLeft: false));
  }

  Future<void> _drainCandidates() async {
    final mine = _pending.where((c) => c['gen'] == _gen).toList();
    _pending.removeWhere((c) => (c['gen'] as num? ?? 0) <= _gen);
    for (final c in mine) {
      try {
        await _pc?.addCandidate(RTCIceCandidate(c['candidate'] as String?, c['sdpMid'] as String?, (c['sdpMLineIndex'] as num?)?.toInt()));
      } catch (_) {}
    }
  }

  Future<void> _dropPeer() async {
    final old = _pc;
    _pc = null;
    _videoSender = _audioSender = null;
    _remoteSet = false;
    _applied = null;
    _bytesBefore += _bytesNow;
    _bytesNow = 0;
    _remote.srcObject = null;
    try {
      await old?.close();
    } catch (_) {}
  }

  /// A fresh connection to the other app, with this side's microphone and camera on it.
  Future<void> _build({bool keepGen = false}) async {
    await _dropPeer();
    if (!keepGen) _gen++;
    _offered = false;
    final gen = _gen;
    final pc = await createPeerConnection({'iceServers': setup.iceServers, if (setup.forceRelay) 'iceTransportPolicy': 'relay', 'sdpSemantics': 'unified-plan', 'bundlePolicy': 'max-bundle'});
    _pc = pc;
    final audio = _media?.getAudioTracks() ?? [];
    final video = _media?.getVideoTracks() ?? [];
    if (audio.isNotEmpty) {
      _audioSender = await pc.addTrack(audio.first, _media!);
    } else if (_doctor) {
      await pc.addTransceiver(kind: RTCRtpMediaType.RTCRtpMediaTypeAudio, init: RTCRtpTransceiverInit(direction: TransceiverDirection.RecvOnly));
    }
    if (video.isNotEmpty) {
      _videoSender = await pc.addTrack(video.first, _media!);
    } else if (_doctor) {
      await pc.addTransceiver(kind: RTCRtpMediaType.RTCRtpMediaTypeVideo, init: RTCRtpTransceiverInit(direction: TransceiverDirection.RecvOnly));
    }
    pc.onIceCandidate = (c) {
      if (c.candidate != null && gen == _gen) _send({'type': 'candidate', 'candidate': c.candidate, 'sdpMid': c.sdpMid, 'sdpMLineIndex': c.sdpMLineIndex, 'gen': gen});
    };
    pc.onTrack = (e) {
      if (gen == _gen && e.streams.isNotEmpty) _remote.srcObject = e.streams.first;
    };
    pc.onConnectionState = (s) {
      if (gen != _gen || _closed) return;
      switch (s) {
        case RTCPeerConnectionState.RTCPeerConnectionStateConnected:
          _restartTimer?.cancel();
          _set(_state.copyWith(phase: CallPhase.live, peerLeft: false));
          _tell(force: true);
        case RTCPeerConnectionState.RTCPeerConnectionStateDisconnected:
          _set(_state.copyWith(phase: CallPhase.reconnecting));
          _scheduleRestart(const Duration(seconds: 4));
        case RTCPeerConnectionState.RTCPeerConnectionStateFailed:
          _set(_state.copyWith(phase: CallPhase.reconnecting));
          _scheduleRestart(Duration.zero);
        default:
          break;
      }
    };
  }

  /// Looks for a new path while the other person is still there; keeps trying until it is found.
  void _scheduleRestart(Duration after) {
    _restartTimer?.cancel();
    _restartTimer = Timer(after, () {
      if (_closed || !_peerHere || _state.phase == CallPhase.live) return;
      if (_doctor) {
        _queue = _queue.then((_) => _offer(iceRestart: true)).catchError((Object _) {});
      } else {
        _send({'type': 'restart'});
      }
      _scheduleRestart(const Duration(seconds: 8));
    });
  }

  Future<void> _offer({bool iceRestart = false}) async {
    final pc = _pc;
    if (pc == null) return;
    final offer = await pc.createOffer(iceRestart ? {'iceRestart': true} : {});
    final sdp = tuneOpus(offer.sdp!);
    await pc.setLocalDescription(RTCSessionDescription(sdp, 'offer'));
    _offered = true;
    _send({'type': 'offer', 'sdp': sdp, 'gen': _gen});
  }

  /// Every two seconds: how is the network, what has the call used, and should the picture change?
  Future<void> _look() async {
    final pc = _pc;
    if (pc == null || _closed || _state.phase != CallPhase.live) return;
    List<StatsReport> stats;
    try {
      stats = await pc.getStats();
    } catch (_) {
      return;
    }
    double loss = 0, rtt = 0;
    double? available;
    int bytes = 0, transportBytes = 0;
    for (final r in stats) {
      final v = r.values;
      switch (r.type) {
        case 'remote-inbound-rtp':
          final l = _num(v['fractionLost']);
          if (l != null && l > loss) loss = l.toDouble();
          final t = _num(v['roundTripTime']);
          if (t != null && t * 1000 > rtt) rtt = t * 1000;
        case 'candidate-pair' when v['nominated'] == true || v['selected'] == true || (v['state'] == 'succeeded' && _num(v['bytesSent']) != null):
          final b = (_num(v['bytesSent']) ?? 0) + (_num(v['bytesReceived']) ?? 0);
          if (b >= bytes) {
            bytes = b.toInt();
            final a = _num(v['availableOutgoingBitrate']);
            if (a != null) available = a / 1000;
            final t = _num(v['currentRoundTripTime']);
            if (t != null && rtt == 0) rtt = t * 1000;
          }
        case 'transport':
          transportBytes += ((_num(v['bytesSent']) ?? 0) + (_num(v['bytesReceived']) ?? 0)).toInt();
      }
    }
    _bytesNow = bytes > transportBytes ? bytes : transportBytes;
    final sample = NetworkSample(loss: loss, rttMs: rtt, availableKbps: available);
    _policy.observe(sample);
    final quality = qualityOf(sample);
    if (quality == CallQuality.good) {
      if (++_healthy >= 150) _policy.forgive(); // five good minutes
    } else {
      _healthy = 0;
    }
    await _applyStep();
    _set(_state.copyWith(quality: quality, bytes: _bytesBefore + _bytesNow, step: _policy.step, pausedByNetwork: _policy.pausedByNetwork));
    _tell();
  }

  static num? _num(Object? v) => v is num ? v : v is String ? num.tryParse(v) : null;

  bool get _sendingVideo => _state.hasCamera && _state.cameraOn && !_policy.step.audioOnly;

  /// Puts the current rung on the outgoing picture (size, smoothness, data) and trims the sound on the lowest rungs.
  Future<void> _applyStep({bool force = false}) async {
    final step = _policy.step;
    if (!force && identical(step, _applied)) return;
    try {
      final sender = _videoSender;
      if (sender != null) {
        final p = sender.parameters;
        if (p.encodings == null || p.encodings!.isEmpty) p.encodings = [RTCRtpEncoding()];
        final e = p.encodings!.first;
        e.active = !step.audioOnly;
        if (!step.audioOnly) {
          e.maxBitrate = step.kbps * 1000;
          e.maxFramerate = step.fps;
          e.scaleResolutionDownBy = captureHeight / step.height;
        }
        await sender.setParameters(p);
      }
      final voice = _audioSender;
      if (voice != null) {
        final p = voice.parameters;
        if (p.encodings == null || p.encodings!.isEmpty) p.encodings = [RTCRtpEncoding()];
        p.encodings!.first.maxBitrate = (_policy.index <= 1 ? audioKbpsLow : audioKbps) * 1000;
        await voice.setParameters(p);
      }
      _applied = step;
    } catch (_) {
      // Not negotiated yet, or the platform refuses a field: tried again on the next look.
    }
  }

  /// Tells the other screen what this side is sending, when it changes.
  void _tell({bool force = false}) {
    final video = _sendingVideo, mic = _state.hasMic && _state.micOn;
    if (!force && video == _toldVideo && mic == _toldMic) return;
    _toldVideo = video;
    _toldMic = mic;
    _send({'type': 'state', 'video': video, 'mic': mic});
  }

  @override
  void toggleMic() {
    if (!_state.hasMic) return;
    final on = !_state.micOn;
    for (final t in _media?.getAudioTracks() ?? <MediaStreamTrack>[]) {
      t.enabled = on;
    }
    _set(_state.copyWith(micOn: on));
    _tell();
  }

  @override
  void toggleCamera() {
    if (!_state.hasCamera) return;
    final on = !_state.cameraOn;
    for (final t in _media?.getVideoTracks() ?? <MediaStreamTrack>[]) {
      t.enabled = on;
    }
    _set(_state.copyWith(cameraOn: on));
    _tell();
  }

  @override
  Future<void> switchCamera() async {
    final tracks = _media?.getVideoTracks() ?? [];
    if (tracks.isEmpty || kIsWeb) return;
    try {
      await Helper.switchCamera(tracks.first);
    } catch (_) {}
  }

  @override
  void setMode(CallMode mode) {
    _policy.setMode(mode);
    _set(_state.copyWith(mode: mode, step: _policy.step, pausedByNetwork: _policy.pausedByNetwork));
    unawaited(_applyStep(force: true).then((_) => _tell()));
  }

  @override
  Future<void> hangUp() async {
    if (_closed) return;
    _send({'type': 'bye'});
    _state = _state.copyWith(phase: CallPhase.ended);
    notifyListeners();
    _closed = true;
    _statsTimer?.cancel();
    _restartTimer?.cancel();
    // Give the goodbye a moment to leave before the connection to the API closes.
    await Future<void>.delayed(const Duration(milliseconds: 150));
    await _events?.cancel();
    await _dropPeer();
    _stopMedia();
    _local.srcObject = null;
    unawaited(WakelockPlus.disable().catchError((_) {}));
    try {
      await _local.dispose();
      await _remote.dispose();
    } catch (_) {}
  }

  @override
  void dispose() {
    unawaited(hangUp());
    super.dispose();
  }
}
