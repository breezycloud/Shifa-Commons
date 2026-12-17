import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'api/api_client.dart';
import 'cache/public_cache.dart';
import 'config.dart';
import 'local_flags.dart';

class PublicDeploymentConfig {
  const PublicDeploymentConfig({
    this.name = AppConfig.brandName,
    this.mode = 'commons',
    this.commonsMode = true,
    this.regionName = 'Abuja, FCT',
    this.timeZone = 'Africa/Lagos',
    this.currencyCode = 'NGN',
    this.currencySymbol = '₦',
    this.currencyLocale = 'en_NG',
    this.emergencyNumbers = const ['112'],
    this.vouchersEnabled = true,
    this.allowInternationalPhones = false,
    this.demoMode = AppConfig.demoMode,
    this.supportContact = '',
    this.privacyNoticeUrl = '',
  });

  final String name;
  final String mode;
  final bool commonsMode;
  final String regionName;
  final String timeZone;
  final String currencyCode;
  final String currencySymbol;
  final String currencyLocale;
  final List<String> emergencyNumbers;
  final bool vouchersEnabled;
  final bool allowInternationalPhones;
  final bool demoMode;
  final String supportContact;
  final String privacyNoticeUrl;

  factory PublicDeploymentConfig.fromJson(Map<String, dynamic> j) => PublicDeploymentConfig(
    name: (j['name'] as String?)?.trim().isNotEmpty == true ? j['name'] as String : AppConfig.brandName,
    mode: j['mode'] as String? ?? 'commons',
    commonsMode: j['commonsMode'] as bool? ?? true,
    regionName: j['regionName'] as String? ?? 'Abuja, FCT',
    timeZone: j['timeZone'] as String? ?? 'Africa/Lagos',
    currencyCode: j['currencyCode'] as String? ?? 'NGN',
    currencySymbol: j['currencySymbol'] as String? ?? '₦',
    currencyLocale: j['currencyLocale'] as String? ?? 'en_NG',
    emergencyNumbers: [
      for (final n in (j['emergencyNumbers'] as List?) ?? const ['112'])
        if (n is String && n.trim().isNotEmpty) n.trim(),
    ],
    vouchersEnabled: j['vouchersEnabled'] as bool? ?? true,
    allowInternationalPhones: j['allowInternationalPhones'] as bool? ?? false,
    demoMode: j['demoMode'] as bool? ?? AppConfig.demoMode,
    supportContact: j['supportContact'] as String? ?? '',
    privacyNoticeUrl: j['privacyNoticeUrl'] as String? ?? '',
  );

  Map<String, dynamic> toJson() => {
    'name': name,
    'mode': mode,
    'commonsMode': commonsMode,
    'regionName': regionName,
    'timeZone': timeZone,
    'currencyCode': currencyCode,
    'currencySymbol': currencySymbol,
    'currencyLocale': currencyLocale,
    'emergencyNumbers': emergencyNumbers,
    'vouchersEnabled': vouchersEnabled,
    'allowInternationalPhones': allowInternationalPhones,
    'demoMode': demoMode,
    'supportContact': supportContact,
    'privacyNoticeUrl': privacyNoticeUrl,
  };
}

/// Fetches public deployment settings from GET /config/public, caching them strictly as non-PHI config
/// and falling back safely to defaults when offline or unmocked in widget tests.
final publicConfigProvider = FutureProvider<PublicDeploymentConfig>((ref) async {
  final cache = ref.read(publicCacheProvider);
  try {
    final json = await ref.read(apiClientProvider).get<Map<String, dynamic>>('/config/public');
    final parsed = PublicDeploymentConfig.fromJson(json);
    await cache.writeJson('public_config', parsed.toJson());
    return parsed;
  } catch (_) {
    final cached = await cache.readJson<PublicDeploymentConfig>(
      'public_config',
      (raw) => PublicDeploymentConfig.fromJson((raw as Map).cast<String, dynamic>()),
    );
    return cached ?? const PublicDeploymentConfig();
  }
});

/// Sync read helper for screens that should not block on FutureProvider loading.
final activePublicConfigProvider = Provider<PublicDeploymentConfig>(
  (ref) => ref.watch(publicConfigProvider).value ?? const PublicDeploymentConfig(),
);

/// Low-data mode preference (local device only): reduces image upload size, caps WebRTC video bitrate,
/// and prefers text/audio fallback over heavy downloads on weak 2G/3G links.
final lowDataModeProvider = NotifierProvider<LowDataModeController, bool>(LowDataModeController.new);

class LowDataModeController extends Notifier<bool> {
  static const _flagKey = 'low_data_mode';

  @override
  bool build() {
    _restore();
    return false;
  }

  Future<void> _restore() async {
    final saved = await ref.read(localFlagsProvider).get(_flagKey);
    if (saved != state) state = saved;
  }

  Future<void> setEnabled(bool enabled) async {
    state = enabled;
    await ref.read(localFlagsProvider).set(_flagKey, enabled);
  }
}
