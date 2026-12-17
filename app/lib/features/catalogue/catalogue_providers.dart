import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/models.dart';
import '../../core/cache/public_cache.dart';
import '../../core/session.dart';

final searchProvider = FutureProvider.autoDispose.family<List<SearchHit>, String>((ref, query) async {
  if (query.trim().length < 2) return const [];
  final place = ref.watch(placeProvider);
  final rows = await ref
      .read(apiClientProvider)
      .get<List<dynamic>>('/products/search', query: {'q': query.trim(), 'lat': place.lat, 'lng': place.lng, 'radiusM': 15000});
  return [for (final r in rows) SearchHit.fromJson(r as Json)];
});

final productProvider = FutureProvider.autoDispose.family<Product, String>(
  (ref, id) async => Product.fromJson(await ref.read(apiClientProvider).get<Map<String, dynamic>>('/products/$id')),
);

final offersProvider = FutureProvider.autoDispose.family<List<Offer>, String>((ref, id) async {
  final place = ref.watch(placeProvider);
  final rows = await ref
      .read(apiClientProvider)
      .get<List<dynamic>>('/products/$id/offers', query: {'lat': place.lat, 'lng': place.lng, 'radiusM': 15000});
  return [for (final r in rows) Offer.fromJson(r as Json)];
});

final nearbyPharmaciesProvider = FutureProvider.autoDispose<List<PharmacyCard>>((ref) async {
  final place = ref.watch(placeProvider);
  final rows = await ref
      .read(apiClientProvider)
      .get<List<dynamic>>('/pharmacies/nearby', query: {'lat': place.lat, 'lng': place.lng, 'radiusM': 10000});
  return [for (final r in rows) PharmacyCard.fromJson(r as Json)];
});

/// Over-the-counter products in stock near the user, with non-PHI read-through caching for offline/flaky links.
final popularProductsProvider = FutureProvider.autoDispose<List<SearchHit>>((ref) async {
  final place = ref.watch(placeProvider);
  final cache = ref.read(publicCacheProvider);
  try {
    final rows = await ref
        .read(apiClientProvider)
        .get<List<dynamic>>('/products/popular', query: {'lat': place.lat, 'lng': place.lng, 'radiusM': 15000, 'limit': 8});
    await cache.writeJson('popular_products', rows);
    return [for (final r in rows) SearchHit.fromJson(r as Json)];
  } catch (e) {
    if (ApiException.from(e).isNetwork) {
      final cached = await cache.readJson<List<SearchHit>>(
        'popular_products',
        (raw) => [for (final r in (raw as List)) SearchHit.fromJson((r as Map).cast<String, dynamic>())],
      );
      if (cached != null) return cached;
    }
    rethrow;
  }
});
