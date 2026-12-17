import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'api/api_client.dart';
import 'api/models.dart';
import 'auth/auth_controller.dart';
import 'config.dart';

final meProvider = FutureProvider<Me>((ref) async {
  ref.watch(authProvider);
  return Me.fromJson(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/me'));
});

final addressesProvider = FutureProvider<List<Address>>((ref) async {
  ref.watch(authProvider);
  final rows = await ref.read(apiClientProvider).get<List<dynamic>>('/me/addresses');
  return [for (final r in rows) Address.fromJson(r as Json)];
});

/// Where "near me" is measured from: the default saved address, else Abuja city centre.
class Place {
  const Place(this.label, this.lat, this.lng, {this.isFallback = false});
  final String label;
  final double lat, lng;
  final bool isFallback;
}

final placeProvider = Provider<Place>((ref) {
  final addresses = ref.watch(addressesProvider).value ?? const [];
  final home = addresses.where((a) => a.isDefault).followedBy(addresses).firstOrNull;
  return home == null
      ? const Place(AppConfig.fallbackLabel, AppConfig.fallbackLat, AppConfig.fallbackLng, isFallback: true)
      : Place(home.area ?? home.label, home.lat, home.lng);
});
