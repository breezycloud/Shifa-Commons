import 'package:flutter/foundation.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:geolocator/geolocator.dart';

import '../core/config.dart';
import '../core/location.dart';

typedef Fix = ({double lat, double lng});

/// Where the rider is. Swapped for a fake in tests.
abstract interface class RiderLocator {
  Future<Fix> current();

  /// Updates as the rider moves (at most every ~20 m).
  Stream<Fix> watch();
}

/// Whether location keeps flowing with the screen off or another app in front. Phones do it with a
/// foreground service (Android) or the location background mode (iOS); a browser tab does not.
bool sharesInBackground(TargetPlatform platform, {required bool web}) =>
    !web && (platform == TargetPlatform.android || platform == TargetPlatform.iOS);

/// How the rider's position stream runs. On Android it becomes a foreground service with an ongoing
/// notification (the system requires one); on iOS it keeps updating in the background with the blue
/// location indicator showing, and the system may not pause it to save power.
LocationSettings riderStreamSettings(TargetPlatform platform, {required bool web}) {
  if (!web && platform == TargetPlatform.android) {
    return AndroidSettings(
      accuracy: LocationAccuracy.high,
      distanceFilter: 20,
      foregroundNotificationConfig: const ForegroundNotificationConfig(
        notificationTitle: '${AppConfig.brandName} Rider: you are online',
        notificationText: 'Sharing your location so customers can follow their delivery.',
        notificationChannelName: 'Rider location',
        setOngoing: true,
        enableWakeLock: true,
      ),
    );
  }
  if (!web && platform == TargetPlatform.iOS) {
    return AppleSettings(
      accuracy: LocationAccuracy.high,
      distanceFilter: 20,
      activityType: ActivityType.automotiveNavigation,
      pauseLocationUpdatesAutomatically: false,
      showBackgroundLocationIndicator: true,
      allowBackgroundLocationUpdates: true,
    );
  }
  return const LocationSettings(accuracy: LocationAccuracy.high, distanceFilter: 20);
}

class _DeviceLocator implements RiderLocator {
  @override
  Future<Fix> current() async {
    final p = await currentPosition(why: 'so customers can follow their delivery');
    return (lat: p.latitude, lng: p.longitude);
  }

  @override
  Stream<Fix> watch() => Geolocator.getPositionStream(
    locationSettings: riderStreamSettings(defaultTargetPlatform, web: kIsWeb),
  ).map((p) => (lat: p.latitude, lng: p.longitude));
}

final riderLocatorProvider = Provider<RiderLocator>((ref) => _DeviceLocator());
