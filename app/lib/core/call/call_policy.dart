/// How the built-in video call spends data. Pure logic, no platform code: the call engine feeds it what the
/// network is doing every couple of seconds and applies the step it answers with.
library;

/// What the person chose for this call.
enum CallMode {
  /// Follow the network: best picture it can carry, sound first.
  auto,

  /// Small picture, little data, whatever the network could carry.
  saver,

  /// No picture sent at all.
  audioOnly,
}

/// One rung of the picture ladder: how much data the picture may use and how large and smooth it is.
class VideoStep {
  const VideoStep(this.kbps, this.height, this.fps);

  /// Most data for the picture, in kilobits per second. 0 = no picture (sound only).
  final int kbps;
  final int height;
  final int fps;

  bool get audioOnly => kbps == 0;

  @override
  String toString() => audioOnly ? 'sound only' : '${height}p $fps fps $kbps kbps';
}

/// The camera is opened at this size; lower steps scale it down rather than reopen the camera.
const captureWidth = 640, captureHeight = 480, captureFps = 20;

/// From nothing to the best picture a consult needs. A face is readable at 180p; 480p shows a rash or a throat.
const videoLadder = [
  VideoStep(0, 0, 0),
  VideoStep(60, 180, 8),
  VideoStep(120, 240, 10),
  VideoStep(250, 360, 15),
  VideoStep(500, 480, 20),
];

/// Sound is small and never the thing to cut: about 20 kbps normally, 12 kbps when the network is at its worst.
const audioKbps = 20, audioKbpsLow = 12;

/// The picture data [saver] mode never goes above.
const saverKbps = 120;

/// What the network did since the last look.
class NetworkSample {
  const NetworkSample({required this.loss, required this.rttMs, this.availableKbps});

  /// Share of what we sent that the other side says never arrived (0 to 1).
  final double loss;

  /// Round trip time in milliseconds.
  final double rttMs;

  /// What the connection estimates it can carry outwards, when it says.
  final double? availableKbps;
}

enum CallQuality { good, fair, poor }

CallQuality qualityOf(NetworkSample s) {
  if (s.loss > 0.10 || s.rttMs > 800 || (s.availableKbps != null && s.availableKbps! < 80)) return CallQuality.poor;
  if (s.loss > 0.03 || s.rttMs > 400 || (s.availableKbps != null && s.availableKbps! < 200)) return CallQuality.fair;
  return CallQuality.good;
}

/// Chooses the rung. Steps down quickly when the network struggles (a frozen call is worse than a small
/// picture), climbs slowly when it is clearly healthy, and waits longer before each new climb after a climb
/// that had to be undone, so a borderline network settles instead of flapping between two sizes.
class BitratePolicy {
  BitratePolicy({required this.maxKbps, this.mode = CallMode.auto}) {
    _step = _ceiling.clamp(0, 3);
  }

  /// The platform's cap on picture data.
  final int maxKbps;
  CallMode mode;

  late int _step;
  int _bad = 0, _good = 0;
  int _goodNeeded = _baseGood;
  bool _lastMoveWasUp = false;

  /// Samples in a row before a climb: 5 looks, 2 seconds apart.
  static const _baseGood = 5, _maxGood = 40;

  /// The highest rung this call may use: the platform's cap, the person's mode.
  int get _ceiling {
    if (mode == CallMode.audioOnly) return 0;
    final cap = mode == CallMode.saver ? (maxKbps < saverKbps ? maxKbps : saverKbps) : maxKbps;
    var top = 1;
    for (var i = 1; i < videoLadder.length; i++) {
      if (videoLadder[i].kbps <= cap) top = i;
    }
    return top;
  }

  int get index => _step.clamp(0, _ceiling);
  VideoStep get step => videoLadder[index];

  /// True when the picture is off because the network cannot carry it, not because the person chose so.
  bool get pausedByNetwork => mode != CallMode.audioOnly && index == 0;

  void setMode(CallMode m) {
    mode = m;
    _bad = _good = 0;
    // Coming back from sound-only starts small and climbs.
    if (_step == 0 && m != CallMode.audioOnly) _step = 1;
    if (_step > _ceiling) _step = _ceiling;
  }

  /// Takes one look at the network and answers the rung to use now.
  VideoStep observe(NetworkSample s) {
    if (mode == CallMode.audioOnly) return step;
    final current = videoLadder[index];
    final starved = s.availableKbps != null && s.availableKbps! < current.kbps * 0.8 + audioKbps;
    final severe = s.loss > 0.25 || (s.availableKbps != null && s.availableKbps! < 40);
    final bad = s.loss > 0.10 || s.rttMs > 800 || starved;

    if (severe || bad) {
      _good = 0;
      _bad++;
      if ((severe || _bad >= 2) && index > 0) {
        _step = index - 1;
        _bad = 0;
        if (_lastMoveWasUp) _goodNeeded = (_goodNeeded * 2).clamp(_baseGood, _maxGood);
        _lastMoveWasUp = false;
      }
      return step;
    }

    _bad = 0;
    final canClimb = index < _ceiling;
    final next = canClimb ? videoLadder[index + 1] : current;
    final healthy = s.loss < 0.03 && s.rttMs < 400 && (s.availableKbps == null || s.availableKbps! > (next.kbps + audioKbps) * 1.3);
    if (!healthy || !canClimb) {
      _good = 0;
      return step;
    }
    if (++_good >= _goodNeeded) {
      _step = index + 1;
      _good = 0;
      _lastMoveWasUp = true;
    }
    return step;
  }

  /// A long healthy stretch forgives earlier trouble.
  void forgive() => _goodNeeded = _baseGood;
}

/// Megabytes ten minutes of a call use at this rung, both directions (the other side sends about the same).
double megabytesPerTenMinutes(int videoKbps) => (videoKbps + audioKbps) * 2 * 600 / 8 / 1000;

/// "850 KB", "12.4 MB".
String dataUsed(int bytes) {
  if (bytes < 1000 * 1000) return '${(bytes / 1000).round()} KB';
  final mb = bytes / (1000 * 1000);
  return '${mb < 100 ? mb.toStringAsFixed(1) : mb.round()} MB';
}

/// Makes the sound cheap and sturdy in a session description: mono speech at about [audioKbps], nothing sent
/// during silence (DTX), and built-in repair of lost packets (FEC), so the voice survives a network that is
/// dropping the picture. Leaves everything else exactly as it was.
String tuneOpus(String sdp, {int kbps = audioKbps}) {
  final lines = sdp.split('\r\n');
  final opus = <String>{};
  for (final l in lines) {
    final m = RegExp(r'^a=rtpmap:(\d+) opus/48000', caseSensitive: false).firstMatch(l);
    if (m != null) opus.add(m.group(1)!);
  }
  if (opus.isEmpty) return sdp;
  const wanted = {'useinbandfec': '1', 'usedtx': '1', 'stereo': '0', 'sprop-stereo': '0'};
  final settings = {...wanted, 'maxaveragebitrate': '${kbps * 1000}'};
  final seen = <String>{};
  final out = <String>[];
  for (final l in lines) {
    final m = RegExp(r'^a=fmtp:(\d+) (.*)$').firstMatch(l);
    if (m != null && opus.contains(m.group(1))) {
      seen.add(m.group(1)!);
      final params = <String, String>{};
      for (final part in m.group(2)!.split(';')) {
        final kv = part.trim().split('=');
        if (kv.first.isNotEmpty) params[kv.first] = kv.length > 1 ? kv.sublist(1).join('=') : '';
      }
      params.addAll(settings);
      out.add('a=fmtp:${m.group(1)} ${params.entries.map((e) => e.value.isEmpty ? e.key : '${e.key}=${e.value}').join(';')}');
    } else {
      out.add(l);
      // An opus line with no settings of its own gets them right after its rtpmap.
      final r = RegExp(r'^a=rtpmap:(\d+) opus/48000', caseSensitive: false).firstMatch(l);
      if (r != null && !lines.any((x) => x.startsWith('a=fmtp:${r.group(1)} '))) {
        out.add('a=fmtp:${r.group(1)} ${settings.entries.map((e) => '${e.key}=${e.value}').join(';')}');
      }
    }
  }
  return out.join('\r\n');
}
