import 'dart:async';
import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/api/models.dart';
import 'package:healthmarket/core/realtime/hub_client.dart';

/// Stands in for the WebSocket: records what the client sends, lets the test play the server.
class FakeLink implements SocketLink {
  FakeLink(this.uri);
  final Uri uri;
  final sent = <Map<String, dynamic>>[];
  final _server = StreamController<dynamic>();
  bool closed = false;

  void reply(Map<String, dynamic> message) => _server.add('${jsonEncode(message)}\u001e');
  void drop() => _server.close();

  @override
  Future<void> get ready async {}
  @override
  Stream<dynamic> get incoming => _server.stream;
  @override
  void send(String data) => sent.addAll(data.split('\u001e').where((r) => r.isNotEmpty).map((r) => jsonDecode(r) as Map<String, dynamic>));
  @override
  Future<void> close() async => closed = true;
}

void main() {
  late List<FakeLink> links;
  HubClient hub({String? token = 'tok'}) => HubClient(
    accessToken: () async => token,
    baseUrl: 'https://api.example.ng',
    connect: (uri) {
      final l = FakeLink(uri);
      links.add(l);
      return l;
    },
    backoff: const [Duration.zero],
  );

  setUp(() => links = []);

  Stream<RiderFix> follow(HubClient h, String orderId) =>
      h.subscribe(hub: '/hubs/tracking', id: orderId, target: 'location').map(RiderFix.fromJson).where((f) => f.orderId == orderId);

  test('connects with the token, handshakes, joins the order and streams its rider', () async {
    final fixes = <RiderFix>[];
    final sub = follow(hub(), 'o1').listen(fixes.add);
    await pumpEventQueue();

    final link = links.single;
    expect(link.uri.toString(), 'wss://api.example.ng/api/v1/hubs/tracking?access_token=tok');
    expect(link.sent.first, {'protocol': 'json', 'version': 1});

    link.reply({});
    await pumpEventQueue();
    expect(link.sent.last, {
      'type': 1,
      'invocationId': 'join',
      'target': 'Join',
      'arguments': ['o1'],
    });

    link.reply({'type': 3, 'invocationId': 'join', 'result': null});
    link.reply({'type': 6});
    link.reply({
      'type': 1,
      'target': 'location',
      'arguments': [
        {'orderId': 'o1', 'lat': 9.07, 'lng': 7.48, 'at': '2026-11-02T12:00:00Z'},
      ],
    });
    link.reply({
      'type': 1,
      'target': 'location',
      'arguments': [
        {'orderId': 'other', 'lat': 1, 'lng': 1, 'at': '2026-11-02T12:00:00Z'},
      ],
    });
    await pumpEventQueue();
    expect(fixes.map((f) => (f.lat, f.lng)), [(9.07, 7.48)]);

    await sub.cancel();
    expect(link.closed, isTrue);
  });

  test('reconnects and joins again after the connection drops', () async {
    final sub = follow(hub(), 'o1').listen((_) {});
    await pumpEventQueue();
    links.single
      ..reply({})
      ..drop();
    await pumpEventQueue();
    await Future<void>.delayed(Duration.zero);
    await pumpEventQueue();

    expect(links, hasLength(2));
    links.last.reply({});
    await pumpEventQueue();
    expect(links.last.sent.last['target'], 'Join');
    await sub.cancel();
  });

  test('a refused join surfaces as HubDenied and is not retried', () async {
    final errors = <Object>[];
    final sub = follow(hub(), 'o1').listen((_) {}, onError: errors.add);
    await pumpEventQueue();
    links.single
      ..reply({})
      ..reply({'type': 3, 'invocationId': 'join', 'error': 'Delivery not found.'});
    await pumpEventQueue();

    expect(errors.single, isA<HubDenied>());
    expect(links, hasLength(1));
    await sub.cancel();
  });

  test('does not connect without a session', () async {
    final sub = follow(hub(token: null), 'o1').listen((_) {});
    await pumpEventQueue();
    expect(links, isEmpty);
    await sub.cancel();
  });
}
