/// Build-time configuration. Pass with --dart-define, e.g.
/// flutter run --dart-define=API_BASE_URL=https://api.example.org --dart-define=BRAND_NAME="Shifa Commons"
abstract final class AppConfig {
  /// Origin of the Shifa Commons API (no trailing slash, no /api/v1).
  static const apiBaseUrl = String.fromEnvironment('API_BASE_URL', defaultValue: 'http://localhost:5180');

  /// Confirmed brand name (overridable at build time via --dart-define=BRAND_NAME=...).
  static const brandName = String.fromEnvironment('BRAND_NAME', defaultValue: 'Shifa Commons');

  /// Enables local demo sign-in shortcut chip when true (never enable in public production builds).
  static const demoMode = bool.fromEnvironment('DEMO_MODE', defaultValue: false);

  /// Map tiles ({z}/{x}/{y}). The OpenStreetMap default is for development only: its usage policy
  /// does not allow production app traffic, so set a commercial provider (MapTiler, Mapbox, Stadia) for release.
  static const mapTileUrl = String.fromEnvironment('MAP_TILE_URL', defaultValue: 'https://tile.openstreetmap.org/{z}/{x}/{y}.png');
  static const mapAttribution = String.fromEnvironment('MAP_ATTRIBUTION', defaultValue: '© OpenStreetMap contributors');

  /// Firebase Cloud Messaging. Push is off unless all four are set; the app id is per platform
  /// (Android, iOS, web), so each build passes its own. Keep them in a file for
  /// --dart-define-from-file. The VAPID key (web push certificate) is needed for web builds only.
  static const firebaseApiKey = String.fromEnvironment('FIREBASE_API_KEY');
  static const firebaseAppId = String.fromEnvironment('FIREBASE_APP_ID');
  static const firebaseSenderId = String.fromEnvironment('FIREBASE_SENDER_ID');
  static const firebaseProjectId = String.fromEnvironment('FIREBASE_PROJECT_ID');
  static const firebaseVapidKey = String.fromEnvironment('FIREBASE_VAPID_KEY');
  static bool get pushConfigured => firebaseApiKey != '' && firebaseAppId != '' && firebaseSenderId != '' && firebaseProjectId != '';

  /// Fallback map point when the user has no saved address: Abuja city centre.
  static const fallbackLat = 9.0579;
  static const fallbackLng = 7.4951;
  static const fallbackLabel = 'Abuja';
}
