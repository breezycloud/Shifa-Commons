import 'dart:async';

import 'package:firebase_core/firebase_core.dart';
import 'package:firebase_messaging/firebase_messaging.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../api/api_client.dart';
import '../auth/auth_controller.dart';
import '../session.dart';
import '../config.dart';

/// A notification as the app sees it. The API puts `type` and `id` in [data] (see the
/// Notifications module's Handlers), plus `pharmacyId` on partner messages.
class PushMessage {
  const PushMessage({this.title, this.body, this.data = const {}});
  final String? title, body;
  final Map<String, String> data;
}

/// The device side of push: Firebase in real builds, a fake in tests.
abstract class PushTransport {
  /// What the API calls this platform: android, ios or web.
  String get platform;
  Future<bool> requestPermission();
  Future<String?> token();
  Stream<String> get tokenRefresh;

  /// Arrives while the app is open; the system shows nothing, so the app does.
  Stream<PushMessage> get foreground;

  /// The user tapped a notification while the app was running in the background.
  Stream<PushMessage> get opened;

  /// The notification that launched the app from closed, if any.
  Future<PushMessage?> initialMessage();
}

/// Null when Firebase is not configured for this build, or the platform has no push.
final pushTransportProvider = Provider<PushTransport?>((ref) {
  final supported = kIsWeb || defaultTargetPlatform == TargetPlatform.android || defaultTargetPlatform == TargetPlatform.iOS;
  return AppConfig.pushConfigured && supported ? FirebasePushTransport() : null;
});

class FirebasePushTransport implements PushTransport {
  static Future<FirebaseApp>? _app;

  Future<FirebaseMessaging> get _messaging async {
    await (_app ??= Firebase.initializeApp(
      options: const FirebaseOptions(
        apiKey: AppConfig.firebaseApiKey,
        appId: AppConfig.firebaseAppId,
        messagingSenderId: AppConfig.firebaseSenderId,
        projectId: AppConfig.firebaseProjectId,
      ),
    ));
    return FirebaseMessaging.instance;
  }

  static PushMessage _from(RemoteMessage m) =>
      PushMessage(title: m.notification?.title, body: m.notification?.body, data: {for (final e in m.data.entries) e.key: '${e.value}'});

  Stream<T> _after<T>(Stream<T> Function() stream) => Stream.fromFuture(_messaging).asyncExpand((_) => stream());

  @override
  String get platform => kIsWeb ? 'web' : (defaultTargetPlatform == TargetPlatform.iOS ? 'ios' : 'android');

  @override
  Future<bool> requestPermission() async {
    final s = await (await _messaging).requestPermission();
    return s.authorizationStatus == AuthorizationStatus.authorized || s.authorizationStatus == AuthorizationStatus.provisional;
  }

  // getToken/onTokenRefresh are deprecated in favour of register()/onRegistered, which yield a Firebase
  // Installation ID. The API sends with FCM HTTP v1 `message.token`, which takes this registration token.
  @override
  Future<String?> token() async =>
      // ignore: deprecated_member_use
      (await _messaging).getToken(vapidKey: kIsWeb && AppConfig.firebaseVapidKey != '' ? AppConfig.firebaseVapidKey : null);

  @override
  // ignore: deprecated_member_use
  Stream<String> get tokenRefresh => _after(() => FirebaseMessaging.instance.onTokenRefresh);

  @override
  Stream<PushMessage> get foreground => _after(() => FirebaseMessaging.onMessage).map(_from);

  @override
  Stream<PushMessage> get opened => _after(() => FirebaseMessaging.onMessageOpenedApp).map(_from);

  @override
  Future<PushMessage?> initialMessage() async {
    final m = await (await _messaging).getInitialMessage();
    return m == null ? null : _from(m);
  }
}

final pushRegistrationProvider = Provider<PushRegistration>(PushRegistration.new);

/// Tells the API which device token belongs to the signed-in account (POST /me/devices),
/// and takes it back on sign-out so the next person on this phone does not get those messages.
class PushRegistration {
  PushRegistration(this._ref);
  final Ref _ref;
  String? _registered;

  PushTransport? get _transport => _ref.read(pushTransportProvider);

  /// Asks for permission the first time. Push is a convenience on top of SMS, so a refusal or
  /// failure is logged and otherwise ignored.
  Future<void> register() async {
    final t = _transport;
    if (t == null) return;
    try {
      if (!await t.requestPermission()) return;
      final token = await t.token();
      if (token != null) await tokenChanged(token);
    } catch (e) {
      debugPrint('Push registration failed: $e');
    }
  }

  Future<void> tokenChanged(String token) async {
    final t = _transport;
    if (t == null) return;
    try {
      await _ref.read(apiClientProvider).post<void>('/me/devices', body: {'token': token, 'platform': t.platform});
      _registered = token;
    } catch (e) {
      debugPrint('Push registration failed: $e');
    }
  }

  /// Call while still signed in (the API needs the account to remove its device).
  Future<void> forget() async {
    final token = _registered;
    if (token == null) return;
    _registered = null;
    try {
      await _ref.read(apiClientProvider).delete<void>('/me/devices/${Uri.encodeComponent(token)}');
    } catch (e) {
      debugPrint('Push unregistration failed: $e');
    }
  }
}

final _uuid = RegExp(r'^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$');

/// An id from a notification's data, only if it is a UUID (it becomes part of a route).
String? pushId(Map<String, String> data, [String key = 'id']) {
  final v = data[key];
  return v != null && _uuid.hasMatch(v) ? v : null;
}

/// Connects push to one app: registers the device while signed in, opens the screen a tapped
/// notification is about, and shows messages that arrive while the app is open.
/// Wrap the router's child with it in MaterialApp.router's builder.
class PushBinding extends ConsumerStatefulWidget {
  const PushBinding({super.key, required this.router, required this.routeFor, this.onArrive, this.onOpen, this.askAfterWelcome = false, required this.child});
  final GoRouter router;

  /// The route a notification opens, or null for one this app does not handle.
  final String? Function(Map<String, String> data) routeFor;

  /// Optional: a handled message arrived while the app is open (e.g. reload a list).
  final void Function(WidgetRef ref, Map<String, String> data)? onArrive;

  /// Optional: a handled message was opened, after routing (e.g. pick a tab on that screen).
  final void Function(WidgetRef ref, Map<String, String> data)? onOpen;

  /// The patient app asks for notification permission in its welcome, not the moment someone signs up.
  final bool askAfterWelcome;
  final Widget child;

  @override
  ConsumerState<PushBinding> createState() => _PushBindingState();
}

class _PushBindingState extends ConsumerState<PushBinding> {
  final _subs = <StreamSubscription<Object?>>[];
  StreamSubscription<String>? _refresh;
  PushMessage? _pending; // tapped before the session was restored

  @override
  void initState() {
    super.initState();
    final t = ref.read(pushTransportProvider);
    if (t == null) return;
    _subs
      ..add(t.opened.listen(_open))
      ..add(t.foreground.listen(_show));
    t.initialMessage().then((m) => m == null ? null : _open(m), onError: (Object e) => debugPrint('Push initial message failed: $e'));
    ref.listenManual(authProvider, (_, s) => _auth(t, s), fireImmediately: true);
  }

  bool get _signedIn => ref.read(authProvider) == AuthStatus.signedIn;

  void _auth(PushTransport t, AuthStatus s) {
    if (s != AuthStatus.signedIn) {
      _refresh?.cancel();
      _refresh = null;
      return;
    }
    final registration = ref.read(pushRegistrationProvider);
    if (widget.askAfterWelcome) {
      // A person already past the welcome registers now; a new one is asked in the welcome itself.
      ref.read(meProvider.future).then<void>((me) async {
        if (me.onboarded) await registration.register();
      }).catchError((Object _) => registration.register());
    } else {
      registration.register();
    }
    _refresh ??= t.tokenRefresh.listen(registration.tokenChanged);
    if (_pending case final m?) {
      _pending = null;
      // After the router has handled the sign-in redirect, or it would send us home again.
      WidgetsBinding.instance.addPostFrameCallback((_) => _open(m));
    }
  }

  void _open(PushMessage m) {
    if (widget.routeFor(m.data) == null || !mounted) return;
    if (_signedIn) {
      _go(m.data);
    } else {
      _pending = m;
    }
  }

  void _go(Map<String, String> data) {
    final loc = widget.routeFor(data);
    if (loc == null || !mounted) return;
    widget.router.go(loc);
    widget.onOpen?.call(ref, data);
  }

  void _show(PushMessage m) {
    final text = [m.title, m.body].whereType<String>().join(': ');
    if (text.isEmpty || !mounted || !_signedIn) return;
    final loc = widget.routeFor(m.data);
    if (loc != null) widget.onArrive?.call(ref, m.data);
    ScaffoldMessenger.of(context)
      ..hideCurrentSnackBar()
      ..showSnackBar(
        SnackBar(
          content: Text(text),
          duration: const Duration(seconds: 6),
          action: loc == null ? null : SnackBarAction(label: 'Open', onPressed: () => _go(m.data)),
        ),
      );
  }

  @override
  void dispose() {
    for (final s in _subs) {
      s.cancel();
    }
    _refresh?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => widget.child;
}
