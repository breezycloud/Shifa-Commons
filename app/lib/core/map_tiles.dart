import 'package:flutter/widgets.dart';
import 'package:flutter_map/flutter_map.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'config.dart';

/// Off in widget tests, which have no network for tiles.
final mapTilesEnabledProvider = Provider<bool>((ref) => true);

/// The base map layer and its attribution, or nothing when tiles are off.
List<Widget> baseMapLayers(WidgetRef ref, {required String userAgent}) => ref.watch(mapTilesEnabledProvider)
    ? [
        TileLayer(urlTemplate: AppConfig.mapTileUrl, userAgentPackageName: userAgent),
        const RichAttributionWidget(attributions: [TextSourceAttribution(AppConfig.mapAttribution)]),
      ]
    : const [];
