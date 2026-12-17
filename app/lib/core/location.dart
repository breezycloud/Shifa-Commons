import 'package:geolocator/geolocator.dart';

/// A readable reason the device position could not be read.
class LocationUnavailable implements Exception {
  LocationUnavailable(this.message);
  final String message;
  @override
  String toString() => message;
}

/// Asks for permission if needed and reads a high-accuracy fix. [why] completes "Allow location access …".
Future<Position> currentPosition({required String why}) async {
  if (!await Geolocator.isLocationServiceEnabled()) throw LocationUnavailable('Turn on location services, then try again.');
  var permission = await Geolocator.checkPermission();
  if (permission == LocationPermission.denied) permission = await Geolocator.requestPermission();
  if (permission == LocationPermission.denied || permission == LocationPermission.deniedForever) {
    throw LocationUnavailable('Allow location access $why.');
  }
  try {
    return await Geolocator.getCurrentPosition(
      locationSettings: const LocationSettings(accuracy: LocationAccuracy.high, timeLimit: Duration(seconds: 20)),
    );
  } catch (_) {
    throw LocationUnavailable('Could not get your location. Try again outdoors or near a window.');
  }
}
