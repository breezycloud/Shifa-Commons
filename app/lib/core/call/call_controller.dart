import 'package:flutter/widgets.dart';

import 'call_policy.dart';

/// What the API hands the app to start a built-in call (POST /consults/{id}/video, provider "builtin").
class CallSetup {
  const CallSetup({required this.consultId, required this.role, required this.iceServers, required this.maxVideoKbps, required this.relay, required this.peerName, this.forceRelay = false});

  factory CallSetup.fromAccess(String consultId, Map<String, dynamic> access, {required String peerName}) {
    final call = access['call'] as Map<String, dynamic>;
    return CallSetup(
      consultId: consultId,
      role: call['role'] as String,
      iceServers: [
        for (final s in call['iceServers'] as List)
          {
            'urls': (s as Map<String, dynamic>)['urls'],
            if (s['username'] != null) 'username': s['username'],
            if (s['credential'] != null) 'credential': s['credential'],
          },
      ],
      maxVideoKbps: (call['maxVideoKbps'] as num).toInt(),
      relay: call['relay'] as bool? ?? false,
      peerName: peerName,
    );
  }

  final String consultId;

  /// "patient" or "doctor". The doctor's app is the one that proposes the connection, so the two never talk over each other.
  final String role;
  final List<Map<String, dynamic>> iceServers;
  final int maxVideoKbps;

  /// Whether the platform has a relay, for networks where two phones cannot reach each other directly.
  final bool relay;

  /// Who is on the other end, for the screen ("Dr Ada Obi", "Your patient").
  final String peerName;

  /// Send everything through the relay, never directly. Only for checking that the relay works.
  final bool forceRelay;
}

enum CallPhase {
  /// Opening the camera and microphone.
  starting,

  /// Ready; the other person is not in the call (yet, or any more).
  waiting,

  /// Both are here; the connection is being made.
  connecting,
  live,

  /// The connection dropped; finding a new path.
  reconnecting,
  ended,

  /// Could not start at all (see [CallState.error]).
  failed,
}

@immutable
class CallState {
  const CallState({
    this.phase = CallPhase.starting,
    this.micOn = true,
    this.cameraOn = true,
    this.hasMic = true,
    this.hasCamera = true,
    this.canSwitchCamera = false,
    this.mode = CallMode.auto,
    this.step = const VideoStep(250, 360, 15),
    this.pausedByNetwork = false,
    this.quality = CallQuality.good,
    this.remoteVideo = false,
    this.remoteMicOn = true,
    this.peerLeft = false,
    this.bytes = 0,
    this.error,
  });

  final CallPhase phase;
  final bool micOn, cameraOn, hasMic, hasCamera, canSwitchCamera;
  final CallMode mode;

  /// The picture this side is sending now.
  final VideoStep step;

  /// The picture is off because the network cannot carry it (sound continues).
  final bool pausedByNetwork;
  final CallQuality quality;

  /// Whether the other person is sending a picture right now.
  final bool remoteVideo;
  final bool remoteMicOn;

  /// The other person was here and left.
  final bool peerLeft;

  /// Data this call has used so far, both directions.
  final int bytes;
  final String? error;

  CallState copyWith({
    CallPhase? phase,
    bool? micOn,
    bool? cameraOn,
    bool? hasMic,
    bool? hasCamera,
    bool? canSwitchCamera,
    CallMode? mode,
    VideoStep? step,
    bool? pausedByNetwork,
    CallQuality? quality,
    bool? remoteVideo,
    bool? remoteMicOn,
    bool? peerLeft,
    int? bytes,
    String? error,
  }) => CallState(
    phase: phase ?? this.phase,
    micOn: micOn ?? this.micOn,
    cameraOn: cameraOn ?? this.cameraOn,
    hasMic: hasMic ?? this.hasMic,
    hasCamera: hasCamera ?? this.hasCamera,
    canSwitchCamera: canSwitchCamera ?? this.canSwitchCamera,
    mode: mode ?? this.mode,
    step: step ?? this.step,
    pausedByNetwork: pausedByNetwork ?? this.pausedByNetwork,
    quality: quality ?? this.quality,
    remoteVideo: remoteVideo ?? this.remoteVideo,
    remoteMicOn: remoteMicOn ?? this.remoteMicOn,
    peerLeft: peerLeft ?? this.peerLeft,
    bytes: bytes ?? this.bytes,
    error: error ?? this.error,
  );
}

/// One built-in call, as the screen sees it. The real one drives WebRTC; tests put a scripted one in its place.
abstract class CallController extends ChangeNotifier {
  CallSetup get setup;
  CallState get state;

  Future<void> start();
  void toggleMic();
  void toggleCamera();
  Future<void> switchCamera();
  void setMode(CallMode mode);

  /// Leaves the call and frees the camera and microphone.
  Future<void> hangUp();

  /// The other person's picture, filling the space it is given.
  Widget remoteView();

  /// This person's own picture.
  Widget localView();
}
