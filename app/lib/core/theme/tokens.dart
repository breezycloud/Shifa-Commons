import 'package:flutter/material.dart';

/// Shifa Emerald & Warm Bronze colour tokens (WCAG 2.2 AA verified in light and dark modes).
@immutable
class AppColors extends ThemeExtension<AppColors> {
  const AppColors({
    required this.canvas,
    required this.surface,
    required this.ink,
    required this.onInk,
    required this.muted,
    required this.line,
    required this.primary,
    required this.primarySoft,
    required this.primaryTile,
    required this.accent,
    required this.accentSoft,
    required this.lilacSoft,
    required this.success,
    required this.warning,
    required this.danger,
    required this.dangerSoft,
  });

  final Color canvas, surface, ink, onInk, muted, line;
  final Color primary, primarySoft, primaryTile, accent, accentSoft, lilacSoft;
  final Color success, warning, danger, dangerSoft;

  static const light = AppColors(
    canvas: Color(0xFFF5F5F2),
    surface: Color(0xFFFFFFFF),
    ink: Color(0xFF131A17),
    onInk: Color(0xFFFFFFFF),
    muted: Color(0xFF57635E),
    line: Color(0xFFE3E7E4),
    primary: Color(0xFF0E7C66),
    primarySoft: Color(0xFFD8F1EB),
    primaryTile: Color(0xFF8AD5C4),
    accent: Color(0xFFB5531E),
    accentSoft: Color(0xFFFCE6D6),
    lilacSoft: Color(0xFFE4E7FA),
    success: Color(0xFF168055),
    warning: Color(0xFF9A6700),
    danger: Color(0xFFC4252B),
    dangerSoft: Color(0xFFFEF0F0),
  );

  static const dark = AppColors(
    canvas: Color(0xFF0E1311),
    surface: Color(0xFF171F1C),
    ink: Color(0xFFF1F5F3),
    onInk: Color(0xFF0E1311),
    muted: Color(0xFF9BA7A3),
    line: Color(0xFF28322F),
    primary: Color(0xFF3AD0AE),
    primarySoft: Color(0xFF143830),
    primaryTile: Color(0xFF1C5246),
    accent: Color(0xFFF0945E),
    accentSoft: Color(0xFF4E2916),
    lilacSoft: Color(0xFF272A45),
    success: Color(0xFF3CC48B),
    warning: Color(0xFFF0B429),
    danger: Color(0xFFFF7A7F),
    dangerSoft: Color(0xFF3A1B1D),
  );

  @override
  AppColors copyWith() => this;

  @override
  AppColors lerp(ThemeExtension<AppColors>? other, double t) => t < 0.5 || other is! AppColors ? this : other;
}

/// Returns WCAG-safe high-contrast ink (white or deep forest charcoal) for any tinted badge or brand tile.
Color contrastInk(Color background) =>
    ThemeData.estimateBrightnessForColor(background) == Brightness.dark ? Colors.white : const Color(0xFF131A17);

abstract final class Radii {
  static const chip = 32.0;
  static const card = 28.0;
  static const tile = 32.0;
  static const field = 20.0;
}

extension AppThemeX on BuildContext {
  AppColors get colors => Theme.of(this).extension<AppColors>()!;
  TextTheme get text => Theme.of(this).textTheme;
}
