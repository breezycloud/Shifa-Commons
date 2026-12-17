import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:flutter_svg/flutter_svg.dart';

/// The prototype's three product tones: tile (top), soft (bottom), button and the bottle's own colours.
class ProductTone {
  const ProductTone({required this.tile, required this.soft, required this.button, required this.cap, required this.body});

  final Color tile, soft, button;
  final Color cap, body;

  static const teal = ProductTone(tile: Color(0xFF8AD5C4), soft: Color(0xFFD8F1EB), button: Color(0xFF0E7C66), cap: Color(0xFF18967D), body: Color(0xFF2CB095));
  static const pink = ProductTone(tile: Color(0xFFF3BC98), soft: Color(0xFFFCE6D6), button: Color(0xFFB5531E), cap: Color(0xFFD06A34), body: Color(0xFFE07D48));
  static const lilac = ProductTone(tile: Color(0xFFB7C0F2), soft: Color(0xFFE4E7FA), button: Color(0xFF4E5DC2), cap: Color(0xFF6675D6), body: Color(0xFF7D8BE0));

  static const all = [teal, pink, lilac];

  /// A stable tone per product, so a medicine keeps its colour everywhere it appears.
  static ProductTone of(String id) => all[id.hashCode.abs() % all.length];
}

String _hex(Color c) => '#${(c.toARGB32() & 0xFFFFFF).toRadixString(16).padLeft(6, '0')}';

/// The prototype's illustrated product (pastel bottle, citrus, capsules), drawn from the same SVG.
/// [label] is the two printed lines on the bottle, e.g. `['Calcium', 'Core']`.
class ProductArt extends StatelessWidget {
  const ProductArt({super.key, required this.tone, required this.label, this.mark = 'shifa', this.width});

  final ProductTone tone;
  final List<String> label;
  final String mark;
  final double? width;

  static String svg(ProductTone t, List<String> label, String mark) {
    String spokes(double cx, double cy, double r) => [0, 45, 90, 135].map((a) {
      final dx = r * math.cos(a * math.pi / 180), dy = r * math.sin(a * math.pi / 180);
      return '<line x1="$cx" y1="$cy" x2="${cx + dx}" y2="${cy + dy}"/><line x1="$cx" y1="$cy" x2="${cx - dx}" y2="${cy - dy}"/>';
    }).join();
    String esc(String s) => s.replaceAll('&', '&amp;').replaceAll('<', '&lt;');
    final l0 = esc(label.isNotEmpty ? label[0] : ''), l1 = esc(label.length > 1 ? label[1] : '');
    return '''
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 300 190">
  <ellipse cx="150" cy="182" rx="128" ry="7" fill="#000000" fill-opacity=".08"/>
  <g><circle cx="78" cy="138" r="44" fill="#F49A2C"/><circle cx="78" cy="138" r="38" fill="#FBC15A"/>
    <g stroke="#F7E3A6" stroke-width="2">${spokes(78, 138, 36)}</g><circle cx="78" cy="138" r="4" fill="#fff"/></g>
  <g><path d="M210 182c-10-30 6-70 44-74 4 36-16 70-44 74z" fill="#F5A623"/><circle cx="238" cy="132" r="42" fill="#F28C1E"/><circle cx="226" cy="120" r="10" fill="#F7B451" opacity=".6"/></g>
  <rect x="118" y="38" width="64" height="16" rx="5" fill="${_hex(t.cap)}"/>
  <rect x="114" y="52" width="72" height="12" rx="4" fill="${_hex(t.cap)}" opacity=".85"/>
  <rect x="106" y="62" width="88" height="118" rx="18" fill="${_hex(t.body)}"/>
  <rect x="106" y="62" width="14" height="118" rx="7" fill="#fff" opacity=".18"/>
  <circle cx="136" cy="112" r="22" fill="#fff" opacity=".35"/>
  <text x="118" y="104" font-family="Helvetica,Arial" font-size="11" fill="#1d2a33">$l0</text>
  <text x="118" y="117" font-family="Helvetica,Arial" font-size="11" fill="#1d2a33">$l1</text>
  <text transform="translate(182 170) rotate(-90)" font-family="Helvetica,Arial" font-weight="700" font-size="26" fill="#1d2a33">${esc(mark)}.</text>
  <g fill="#fff" stroke="#e6e6e6"><rect x="150" y="170" width="24" height="10" rx="5"/><rect x="160" y="160" width="22" height="10" rx="5" transform="rotate(-25 171 165)"/></g>
</svg>''';
  }

  @override
  Widget build(BuildContext context) => SvgPicture.string(svg(tone, label, mark), width: width, fit: BoxFit.contain);
}

/// The product tile: tone-coloured top 62%, soft bottom, art standing on the split. Used on Home and the product page.
class ProductTile extends StatelessWidget {
  const ProductTile({super.key, required this.tone, required this.label, this.height = 190, this.radius = 32, this.split = 0.62});

  final ProductTone tone;
  final List<String> label;
  final double height;
  final double radius;
  final double split;

  @override
  Widget build(BuildContext context) => ClipRRect(
    borderRadius: BorderRadius.circular(radius),
    child: Container(
      height: height,
      decoration: BoxDecoration(
        gradient: LinearGradient(begin: Alignment.topCenter, end: Alignment.bottomCenter, colors: [tone.tile, tone.tile, tone.soft, tone.soft], stops: [0, split, split, 1]),
      ),
      alignment: Alignment.bottomCenter,
      child: FractionallySizedBox(widthFactor: 0.88, child: ProductArt(tone: tone, label: label)),
    ),
  );
}
