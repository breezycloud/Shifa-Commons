import 'package:flutter/material.dart';
import 'package:flutter_svg/flutter_svg.dart';

/// The Shifa brand mark: woven Emerald "S" + Soft Mint capsule + Warm Bronze care dot.
/// When [badged] is true, renders inside a rounded Deep Emerald app-icon tile (for sign-in and sidebars).
class ShifaMark extends StatelessWidget {
  const ShifaMark({super.key, this.size = 44, this.badged = true});

  final double size;
  final bool badged;

  static String _svg({required String sColor, required String capsuleColor, required double capsuleOpacity, required String dotColor}) => '''
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100" fill="none">
  <path d="M 25.5 38 H 24 A 12 12 0 0 0 24 62 H 44.5" stroke="$capsuleColor" stroke-opacity="$capsuleOpacity" stroke-width="9" stroke-linecap="round" stroke-linejoin="round"/>
  <path d="M 55.5 38 H 76 A 12 12 0 0 1 76 62 H 74.5" stroke="$capsuleColor" stroke-opacity="$capsuleOpacity" stroke-width="9" stroke-linecap="round" stroke-linejoin="round"/>
  <path d="M 62 25.5 A 12 12 0 0 0 38 25.5 V 35 C 38 46.5 62 53.5 62 65 V 74.5 A 12 12 0 0 1 38 74.5" stroke="$sColor" stroke-width="9" stroke-linecap="round" stroke-linejoin="round"/>
  <circle cx="77" cy="21" r="6" fill="$dotColor"/>
</svg>''';

  @override
  Widget build(BuildContext context) {
    final dark = Theme.of(context).brightness == Brightness.dark;
    if (badged) {
      final doc = _svg(sColor: '#FFFFFF', capsuleColor: '#8AD5C4', capsuleOpacity: 1.0, dotColor: '#F0945E');
      return Container(
        width: size,
        height: size,
        decoration: BoxDecoration(color: const Color(0xFF0E7C66), borderRadius: BorderRadius.circular(size * 0.32)),
        padding: EdgeInsets.all(size * 0.14),
        child: SvgPicture.string(doc, width: size * 0.72, height: size * 0.72),
      );
    }
    final doc = dark
        ? _svg(sColor: '#3AD0AE', capsuleColor: '#3AD0AE', capsuleOpacity: 0.72, dotColor: '#F0945E')
        : _svg(sColor: '#0E7C66', capsuleColor: '#8AD5C4', capsuleOpacity: 1.0, dotColor: '#B5531E');
    return SizedBox.square(dimension: size, child: SvgPicture.string(doc, width: size, height: size));
  }
}
