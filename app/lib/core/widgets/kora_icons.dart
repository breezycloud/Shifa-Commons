import 'package:flutter/material.dart';
import 'package:flutter_svg/flutter_svg.dart';

/// The prototype's line icons, drawn from the same SVG paths (24 px grid, 1.7 stroke, round caps).
/// `design/prototype.html` is the source: keep the names and paths in step with its `I` table.
abstract final class KoraIcons {
  static const back = '<path d="M15 5l-7 7 7 7"/>';
  static const heart = '<path d="M12 20s-7.5-4.6-9.2-9.3C1.6 7.2 4 4 7.3 4c2 0 3.6 1.1 4.7 2.7C13.1 5.1 14.7 4 16.7 4 20 4 22.4 7.2 21.2 10.7 19.5 15.4 12 20 12 20z"/>';
  static const bell = '<path d="M6 16V11a6 6 0 1112 0v5l1.5 2h-15L6 16z"/><path d="M10 20.5a2 2 0 004 0"/>';
  static const pin = '<path d="M12 21s-7-6.2-7-11.5A7 7 0 0119 9.5C19 14.8 12 21 12 21z"/><circle cx="12" cy="9.5" r="2.5"/>';
  static const search = '<circle cx="11" cy="11" r="7"/><path d="M20 20l-3.5-3.5"/>';
  static const cam = '<rect x="3" y="7" width="18" height="13" rx="4"/><path d="M8.5 7l1.5-3h4l1.5 3"/><circle cx="12" cy="13.5" r="3.5"/>';
  static const bag = '<path d="M5 8h14l-1 12H6L5 8z"/><path d="M9 8V6a3 3 0 016 0v2"/><path d="M9.5 11.5h.01M14.5 11.5h.01"/>';
  static const store = '<circle cx="12" cy="9" r="3"/><path d="M12 21s-6.5-5.4-6.5-11A6.5 6.5 0 0118.5 10c0 5.6-6.5 11-6.5 11z"/><path d="M5 21h14"/>';
  static const clock = '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>';
  static const home = '<path d="M4 10.5L12 4l8 6.5V20H4z"/>';
  static const orders = '<rect x="5" y="4" width="14" height="17" rx="3"/><path d="M9 4.5V3h6v1.5M9 10h6M9 14h6M9 18h3"/>';
  static const scan = '<path d="M4 9V7a3 3 0 013-3h2M15 4h2a3 3 0 013 3v2M20 15v2a3 3 0 01-3 3h-2M9 20H7a3 3 0 01-3-3v-2M4 12h16"/>';
  static const ai = '<path d="M12 3a9 9 0 00-7.8 13.5L3 21l4.6-1.2A9 9 0 1012 3z"/><path d="M8.3 15l1.9-6h.6l1.9 6M9 13h3M15 9v6"/>';
  static const user = '<circle cx="12" cy="12" r="9"/><circle cx="12" cy="10" r="3"/><path d="M6.5 18.5c1.3-2 3.2-3 5.5-3s4.2 1 5.5 3"/>';
  static const minus = '<path d="M5 12h14"/>';
  static const plus = '<path d="M12 5v14M5 12h14"/>';
  static const more = '<circle cx="6" cy="12" r="1"/><circle cx="12" cy="12" r="1"/><circle cx="18" cy="12" r="1"/>';
  static const gallery = '<rect x="4" y="4" width="13" height="13" rx="3"/><path d="M8 20h8a4 4 0 004-4V8"/><path d="M4 13l4-3 5 5"/>';
  static const flashoff = '<path d="M13 3L6 13h5l-1 8 7-10h-5l1-8z"/><path d="M4 4l16 16"/>';
  static const check = '<path d="M5 12.5l4.5 4.5L19 7.5"/>';
  static const steth = '<path d="M6 3v6a5 5 0 0010 0V3"/><path d="M11 14v2a5 5 0 0010 0v-1"/><circle cx="21" cy="13" r="2"/>';
  static const flask = '<path d="M9 3h6M10 3v6L4.5 18.5A2 2 0 006.2 21.5h11.6a2 2 0 001.7-3L14 9V3"/><path d="M7 15h10"/>';
  static const repeat = '<path d="M17 2l3 3-3 3"/><path d="M4 11V9a4 4 0 014-4h12M7 22l-3-3 3-3"/><path d="M20 13v2a4 4 0 01-4 4H4"/>';
  static const shield = '<path d="M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6l8-3z"/><path d="M9 12l2 2 4-4"/>';
  static const send = '<path d="M4 12l16-8-6 16-2-7-8-1z"/>';
  static const bike = '<circle cx="6" cy="17" r="3"/><circle cx="18" cy="17" r="3"/><path d="M6 17l4-8h5l3 8M9 9h-2M14 6h2l2 3"/>';
  static const alert = '<path d="M12 3l10 18H2L12 3z"/><path d="M12 10v4M12 17.5h.01"/>';
  static const family = '<circle cx="8" cy="8" r="3"/><circle cx="17" cy="9" r="2.5"/><path d="M3 20c0-3 2.2-5 5-5s5 2 5 5M13.5 20c0-2.3 1.5-4 3.5-4s3.5 1.7 3.5 4"/>';
  static const card = '<rect x="3" y="5" width="18" height="14" rx="3"/><path d="M3 10h18"/>';
  static const doc = '<path d="M7 3h7l5 5v13H7z"/><path d="M14 3v5h5M10 13h6M10 17h6"/>';
  static const lock = '<rect x="5" y="10" width="14" height="11" rx="3"/><path d="M8 10V7a4 4 0 018 0v3"/>';
  static const sun = '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M2 12h2M20 12h2M5 5l1.4 1.4M17.6 17.6L19 19M5 19l1.4-1.4M17.6 6.4L19 5"/>';
  static const grid = '<rect x="4" y="4" width="7" height="7" rx="2"/><rect x="13" y="4" width="7" height="7" rx="2"/><rect x="4" y="13" width="7" height="7" rx="2"/><rect x="13" y="13" width="7" height="7" rx="2"/>';
  static const headset = '<path d="M4 14v-2a8 8 0 0116 0v2"/><rect x="3" y="13" width="4" height="6" rx="2"/><rect x="17" y="13" width="4" height="6" rx="2"/><path d="M19 19c0 1.5-2 2.5-5 2.5"/>';
  static const gavel = '<path d="M13 4l7 7-3 3-7-7 3-3z"/><path d="M9 8L4 13l3 3 5-5M5 20h9"/>';
  static const bank = '<path d="M3 9l9-5 9 5H3z"/><path d="M5 9v8M9.5 9v8M14.5 9v8M19 9v8M3 20h18"/>';
  static const box = '<path d="M4 8l8-4 8 4v8l-8 4-8-4V8z"/><path d="M4 8l8 4 8-4M12 12v8"/>';
  static const calendar = '<rect x="4" y="5" width="16" height="15" rx="3"/><path d="M8 3v4M16 3v4M4 10h16"/>';
  static const wallet = '<path d="M4 7a3 3 0 013-3h11v4"/><rect x="4" y="7" width="16" height="13" rx="3"/><circle cx="16.5" cy="13.5" r="1.2"/>';
  static const gear = '<circle cx="12" cy="12" r="3"/><path d="M12 3v2.5M12 18.5V21M3 12h2.5M18.5 12H21M5.6 5.6l1.8 1.8M16.6 16.6l1.8 1.8M5.6 18.4l1.8-1.8M16.6 7.4l1.8-1.8"/>';
  static const logout = '<path d="M10 4H7a3 3 0 00-3 3v10a3 3 0 003 3h3"/><path d="M15 8l4 4-4 4M19 12H9"/>';
  static const chart = '<path d="M5 20V10M12 20V4M19 20v-7"/>';
  static const chevron = '<path d="M9 5l7 7-7 7"/>';
  static const trend = '<path d="M4 16l5-5 4 4 7-8"/><path d="M15 7h5v5"/>';
  static const users = '<circle cx="9" cy="8" r="3"/><circle cx="17" cy="9" r="2.5"/><path d="M3 20c0-3 2.5-5 6-5s6 2 6 5M15 15c3 0 6 1.5 6 4.5"/>';
  static const alertCircle = '<circle cx="12" cy="12" r="9"/><path d="M12 7v6M12 16.5h.01"/>';
  static const plus2 = '<path d="M12 5v14M5 12h14"/>';
  static const pill = '<rect x="3" y="8" width="18" height="8" rx="4" transform="rotate(-35 12 12)"/><path d="M9.5 8.5l5 7"/>';
}

/// One prototype icon. [filled] fills the shape with the same colour, as the active tab does.
class KoraIcon extends StatelessWidget {
  const KoraIcon(this.svg, {super.key, this.size = 22, this.color, this.filled = false, this.strokeWidth = 1.7});

  final String svg;
  final double size;
  final Color? color;
  final bool filled;
  final double strokeWidth;

  @override
  Widget build(BuildContext context) {
    final tint = color ?? IconTheme.of(context).color ?? DefaultTextStyle.of(context).style.color ?? Colors.black;
    final hex = '#${(tint.toARGB32() & 0xFFFFFF).toRadixString(16).padLeft(6, '0')}';
    final doc =
        '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="${filled ? hex : 'none'}" stroke="$hex" '
        'stroke-width="$strokeWidth" stroke-linecap="round" stroke-linejoin="round">$svg</svg>';
    return SizedBox.square(dimension: size, child: SvgPicture.string(doc, width: size, height: size));
  }
}
