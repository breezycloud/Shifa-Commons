import 'dart:async';
import 'dart:convert';
import 'dart:math';

import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:web_socket_channel/web_socket_channel.dart';

import '../api/api_client.dart';
import '../config.dart';

/// The transport under the hub client; tests stand in for the WebSocket.
abstract interface class SocketLink {
  Future<void> get ready;
  Stream<dynamic> get incoming;
  void send(String data);
  Future<void> close();
}

typedef SocketConnector = SocketLink Function(Uri uri);

class _WebSocketLink implements SocketLink {
  _WebSocketLink(Uri uri) : _channel = WebSocketChannel.connect(uri);
  final WebSocketChannel _channel;

  @override
  Future<void> get ready => _channel.ready;
  @override
  Stream<dynamic> get incoming => _channel.stream;
  @override
  void send(String data) => _channel.sink.add(data);
  @override
  Future<void> close() => _channel.sink.close();
}

/// The hub refused to join (e.g. not the caller's order or consult). Not retried.
class HubDenied implements Exception {
  HubDenied(this.message);
  final String message;
  @override
  String toString() => message;
}

/// Something that happened on a hub connection: a message from the server, or the group was (re)joined.
sealed class HubEvent {}

/// The server sent [target] with this payload (its first argument).
class HubMessage extends HubEvent {
  HubMessage(this.target, this.payload);
  final String target;
  final Map<String, dynamic> payload;
}

/// The group is joined, now or again after a reconnect. [invoke] calls a hub method on this connection
/// (fire and forget); it does nothing once the connection has dropped.
class HubJoined extends HubEvent {
  HubJoined(this.invoke);
  final void Function(String method, List<Object?> arguments) invoke;
}

/// The connection dropped; the client is reconnecting.
class HubLost extends HubEvent {}

final hubClientProvider = Provider<HubClient>((ref) => HubClient(accessToken: () async => (await ref.read(tokenStoreProvider).read())?.access));

/// Subscribes to one group on one of the API's SignalR hubs, speaking the SignalR JSON protocol over a
/// WebSocket directly: handshake, invoke `Join(id)`, then stream the arguments of [target] messages.
/// Reconnects (and joins again) with backoff while listened to. Pushes are a speed-up only: callers
/// keep the REST endpoint as the source of truth.
///
/// Hubs: /hubs/tracking (Join(orderId) → "location"), /hubs/consult (Join(consultId) → "message", and "signal" for the built-in video call).
class HubClient {
  HubClient({
    required Future<String?> Function() accessToken,
    SocketConnector? connect,
    String baseUrl = AppConfig.apiBaseUrl,
    this.keepAlive = const Duration(seconds: 15),
    this.backoff = const [Duration(seconds: 2), Duration(seconds: 5), Duration(seconds: 10), Duration(seconds: 30)],
  }) : _token = accessToken,
       _connect = connect ?? _WebSocketLink.new,
       _base = baseUrl;

  final Future<String?> Function() _token;
  final SocketConnector _connect;
  final String _base;

  /// Under the server's 30 s client timeout.
  final Duration keepAlive;
  final List<Duration> backoff;

  static const _separator = '\u001e';

  Uri _uri(String hub, String token) {
    final http = Uri.parse('$_base/api/v1$hub');
    // Browsers cannot set headers on a WebSocket upgrade; the API reads ?access_token= on hub routes only.
    return http.replace(scheme: http.scheme == 'https' ? 'wss' : 'ws', queryParameters: {'access_token': token});
  }

  Stream<Map<String, dynamic>> subscribe({required String hub, required String id, required String target}) =>
      events(hub: hub, id: id).where((e) => e is HubMessage && e.target == target).map((e) => (e as HubMessage).payload);

  /// Everything on one group of a hub, for callers that also talk back (the built-in video call passes its
  /// set-up messages this way): [HubJoined] carries the way to invoke hub methods, [HubMessage] every push.
  Stream<HubEvent> events({required String hub, required String id}) {
    late final StreamController<HubEvent> out;
    SocketLink? link;
    StreamSubscription<dynamic>? sub;
    Timer? ping, retry;
    var stopped = false;
    var failures = 0;

    Future<void> drop() async {
      if (link != null && !stopped && out.hasListener) out.add(HubLost());
      ping?.cancel();
      await sub?.cancel();
      sub = null;
      final l = link;
      link = null;
      if (l != null) unawaited(l.close().catchError((_) {}));
    }

    late Future<void> Function() open;

    void reconnectLater() {
      if (stopped) return;
      retry = Timer(backoff[min(failures, backoff.length - 1)], () => open());
      failures++;
    }

    void handle(Map<String, dynamic> m, void Function() onHandshake) {
      if (!m.containsKey('type')) {
        // Handshake reply: {} or {"error": "..."}.
        if (m['error'] != null) throw StateError('Handshake failed: ${m['error']}');
        onHandshake();
        return;
      }
      switch (m['type']) {
        case 1:
          final args = m['arguments'] as List;
          if (args.isNotEmpty && args.first is Map<String, dynamic>) out.add(HubMessage(m['target'] as String, args.first as Map<String, dynamic>));
        case 3 when m['invocationId'] == 'join' && m['error'] != null:
          stopped = true;
          out.addError(HubDenied(m['error'] as String));
          unawaited(drop());
        case 3 when m['invocationId'] == 'join':
          final joined = link;
          out.add(HubJoined((method, arguments) {
            if (identical(link, joined)) joined?.send('${jsonEncode({'type': 1, 'target': method, 'arguments': arguments})}$_separator');
          }));
        case 7:
          throw StateError('Server closed the connection: ${m['error'] ?? 'no reason'}');
      }
    }

    open = () async {
      if (stopped) return;
      final token = await _token();
      if (token == null || stopped) return;
      try {
        final l = _connect(_uri(hub, token));
        link = l;
        await l.ready;
        if (stopped) return await drop();
        sub = l.incoming.listen(
          (data) {
            try {
              for (final record in (data as String).split(_separator).where((r) => r.isNotEmpty)) {
                handle(jsonDecode(record) as Map<String, dynamic>, () {
                  failures = 0;
                  l.send(
                    '${jsonEncode({
                      'type': 1,
                      'invocationId': 'join',
                      'target': 'Join',
                      'arguments': [id],
                    })}$_separator',
                  );
                });
              }
            } catch (_) {
              unawaited(drop().then((_) => reconnectLater()));
            }
          },
          onError: (Object _) => unawaited(drop().then((_) => reconnectLater())),
          onDone: () => unawaited(drop().then((_) => reconnectLater())),
          cancelOnError: true,
        );
        l.send('${jsonEncode({'protocol': 'json', 'version': 1})}$_separator');
        ping = Timer.periodic(keepAlive, (_) => link?.send('${jsonEncode({'type': 6})}$_separator'));
      } catch (_) {
        await drop();
        reconnectLater();
      }
    };

    out = StreamController<HubEvent>(
      onListen: () => open(),
      onCancel: () async {
        stopped = true;
        retry?.cancel();
        await drop();
      },
    );
    return out.stream;
  }
}
