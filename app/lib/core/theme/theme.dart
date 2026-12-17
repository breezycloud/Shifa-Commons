import 'package:flutter/material.dart';

import 'tokens.dart';

ThemeData buildTheme(Brightness brightness) {
  final c = brightness == Brightness.light ? AppColors.light : AppColors.dark;
  final scheme = ColorScheme.fromSeed(
    seedColor: c.primary,
    brightness: brightness,
  ).copyWith(primary: c.ink, onPrimary: c.onInk, secondary: c.primary, surface: c.surface, onSurface: c.ink, error: c.danger);
  final base = ThemeData(useMaterial3: true, colorScheme: scheme, brightness: brightness);

  // Type scale from the prototype: light "Find your" over semibold "Medicines fast", heavy prices.
  final text = base.textTheme
      .apply(bodyColor: c.ink, displayColor: c.ink)
      .copyWith(
        displaySmall: base.textTheme.displaySmall?.copyWith(fontWeight: FontWeight.w600, height: 1.08, letterSpacing: -0.4, color: c.ink),
        headlineMedium: base.textTheme.headlineMedium?.copyWith(fontWeight: FontWeight.w800, letterSpacing: -0.6, color: c.ink),
        titleLarge: base.textTheme.titleLarge?.copyWith(fontWeight: FontWeight.w600, color: c.ink),
        titleMedium: base.textTheme.titleMedium?.copyWith(fontWeight: FontWeight.w600, color: c.ink),
        bodyMedium: base.textTheme.bodyMedium?.copyWith(fontSize: 15, height: 1.45, color: c.ink),
        bodyLarge: base.textTheme.bodyLarge?.copyWith(fontSize: 16, color: c.ink),
        labelSmall: base.textTheme.labelSmall?.copyWith(letterSpacing: 0.8, fontWeight: FontWeight.w600, color: c.muted),
      );

  return base.copyWith(
    scaffoldBackgroundColor: c.canvas,
    textTheme: text,
    extensions: [c],
    appBarTheme: AppBarTheme(
      backgroundColor: c.canvas,
      foregroundColor: c.ink,
      elevation: 0,
      scrolledUnderElevation: 0,
      centerTitle: true,
      titleTextStyle: TextStyle(fontSize: 19, fontWeight: FontWeight.w600, color: c.ink),
    ),
    navigationBarTheme: NavigationBarThemeData(
      backgroundColor: c.surface,
      surfaceTintColor: Colors.transparent,
      indicatorColor: c.primarySoft,
      elevation: 0,
      labelTextStyle: WidgetStateProperty.resolveWith(
        (st) => TextStyle(fontSize: 12, fontWeight: st.contains(WidgetState.selected) ? FontWeight.w600 : FontWeight.w400, color: st.contains(WidgetState.selected) ? c.ink : c.muted),
      ),
      iconTheme: WidgetStateProperty.resolveWith((st) => IconThemeData(color: st.contains(WidgetState.selected) ? c.ink : c.muted)),
    ),
    navigationRailTheme: NavigationRailThemeData(
      backgroundColor: c.canvas,
      indicatorColor: c.surface,
      selectedIconTheme: IconThemeData(color: c.ink),
      unselectedIconTheme: IconThemeData(color: c.muted),
      selectedLabelTextStyle: TextStyle(fontWeight: FontWeight.w600, color: c.ink),
      unselectedLabelTextStyle: TextStyle(color: c.muted),
    ),
    cardTheme: CardThemeData(
      color: c.surface,
      elevation: 0,
      margin: EdgeInsets.zero,
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(Radii.card)),
    ),
    filledButtonTheme: FilledButtonThemeData(
      style: FilledButton.styleFrom(
        backgroundColor: c.ink,
        foregroundColor: c.onInk,
        minimumSize: const Size.fromHeight(58),
        shape: const StadiumBorder(),
        textStyle: const TextStyle(fontSize: 16, fontWeight: FontWeight.w600),
      ),
    ),
    outlinedButtonTheme: OutlinedButtonThemeData(
      style: OutlinedButton.styleFrom(
        foregroundColor: c.ink,
        minimumSize: const Size.fromHeight(48),
        shape: const StadiumBorder(),
        side: BorderSide(color: c.line),
        backgroundColor: c.surface,
      ),
    ),
    inputDecorationTheme: InputDecorationTheme(
      filled: true,
      fillColor: c.surface,
      contentPadding: const EdgeInsets.symmetric(horizontal: 20, vertical: 16),
      border: OutlineInputBorder(borderRadius: BorderRadius.circular(Radii.field), borderSide: BorderSide.none),
      enabledBorder: OutlineInputBorder(borderRadius: BorderRadius.circular(Radii.field), borderSide: BorderSide.none),
      focusedBorder: OutlineInputBorder(
        borderRadius: BorderRadius.circular(Radii.field),
        borderSide: BorderSide(color: c.primary, width: 2),
      ),
      hintStyle: TextStyle(color: c.muted),
    ),
    snackBarTheme: SnackBarThemeData(
      backgroundColor: c.ink,
      contentTextStyle: TextStyle(color: c.onInk, fontWeight: FontWeight.w600),
      behavior: SnackBarBehavior.floating,
      shape: const StadiumBorder(),
    ),
    dividerTheme: DividerThemeData(color: c.line, space: 1),
    chipTheme: ChipThemeData(
      shape: const StadiumBorder(),
      side: BorderSide.none,
      backgroundColor: c.surface,
      selectedColor: c.ink,
      checkmarkColor: c.onInk,
      showCheckmark: false,
      labelStyle: TextStyle(fontSize: 14, fontWeight: FontWeight.w600, color: c.ink),
      secondaryLabelStyle: TextStyle(fontSize: 14, fontWeight: FontWeight.w600, color: c.onInk),
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 10),
    ),
    segmentedButtonTheme: SegmentedButtonThemeData(
      style: ButtonStyle(
        shape: const WidgetStatePropertyAll(StadiumBorder()),
        side: const WidgetStatePropertyAll(BorderSide.none),
        backgroundColor: WidgetStateProperty.resolveWith((s) => s.contains(WidgetState.selected) ? c.ink : c.surface),
        foregroundColor: WidgetStateProperty.resolveWith((s) => s.contains(WidgetState.selected) ? c.onInk : c.ink),
        textStyle: const WidgetStatePropertyAll(TextStyle(fontSize: 14, fontWeight: FontWeight.w600)),
        iconColor: WidgetStateProperty.resolveWith((s) => s.contains(WidgetState.selected) ? c.onInk : c.ink),
      ),
      selectedIcon: const SizedBox.shrink(),
    ),
    dialogTheme: DialogThemeData(backgroundColor: c.surface, shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(Radii.card))),
    bottomSheetTheme: BottomSheetThemeData(
      backgroundColor: c.surface,
      shape: const RoundedRectangleBorder(borderRadius: BorderRadius.vertical(top: Radius.circular(32))),
      showDragHandle: true,
    ),
    listTileTheme: ListTileThemeData(iconColor: c.ink, textColor: c.ink),
    tabBarTheme: TabBarThemeData(
      dividerColor: Colors.transparent,
      indicatorSize: TabBarIndicatorSize.tab,
      indicator: BoxDecoration(color: c.ink, borderRadius: BorderRadius.circular(999)),
      labelColor: c.onInk,
      unselectedLabelColor: c.ink,
      labelStyle: const TextStyle(fontSize: 14, fontWeight: FontWeight.w600),
      unselectedLabelStyle: const TextStyle(fontSize: 14, fontWeight: FontWeight.w500),
      splashBorderRadius: BorderRadius.circular(999),
    ),
  );
}
