import 'package:intl/intl.dart';

/// Formats minor currency units (e.g. kobo, cents) cleanly for the configured deployment currency.
String money(int minorUnits, {String locale = 'en_NG', String symbol = '₦'}) {
  final whole = minorUnits % 100 == 0;
  try {
    return NumberFormat.currency(locale: locale, symbol: symbol, decimalDigits: whole ? 0 : 2).format(minorUnits / 100);
  } catch (_) {
    final val = minorUnits / 100;
    return '$symbol${whole ? val.toStringAsFixed(0) : val.toStringAsFixed(2)}';
  }
}

/// Money is integer kobo everywhere (₦1 = 100 kobo), formatted only for display.
String naira(int kobo) => money(kobo);

/// Abuja local time (WAT, UTC+1, no daylight saving) for any instant from the API.
DateTime toWat(DateTime t) => t.toUtc().add(const Duration(hours: 1));

/// A wall-clock time in Abuja (WAT, UTC+1, no daylight saving) as a UTC instant.
DateTime fromWat(int year, int month, int day, [int hour = 0, int minute = 0]) =>
    DateTime.utc(year, month, day, hour, minute).subtract(const Duration(hours: 1));

/// Today's calendar date in Abuja.
DateTime watToday() {
  final t = toWat(DateTime.now());
  return DateTime(t.year, t.month, t.day);
}

String watTime(DateTime t) => DateFormat('h:mm a').format(toWat(t));

String watDateTime(DateTime t) => DateFormat('EEE d MMM, h:mm a').format(toWat(t));

String watDate(DateTime t) => DateFormat('d MMM yyyy').format(toWat(t));

/// Order and booking statuses come from the API as snake_case codes.
String humanStatus(String code) => switch (code) {
  'pending_payment' => 'Awaiting payment',
  'out_for_delivery' => 'On the way',
  'needs_clarification' => 'Needs more detail',
  'in_review' => 'Being reviewed',
  'delivery_failed' => 'Delivery failed',
  _ => code.isEmpty ? code : '${code[0].toUpperCase()}${code.substring(1).replaceAll('_', ' ')}',
};

/// "just now", "12 min ago", "3 h ago", then the date.
String ago(DateTime t, {DateTime? now}) {
  final d = (now ?? DateTime.now()).difference(t);
  if (d.inMinutes < 1) return 'just now';
  if (d.inMinutes < 60) return '${d.inMinutes} min ago';
  if (d.inHours < 24) return '${d.inHours} h ago';
  return watDate(t);
}

/// The order reference people read out and type, e.g. "#9EC089" (same as the API's OrderReference).
String orderRef(String id) {
  final hex = id.replaceAll('-', '');
  return '#${(hex.length > 6 ? hex.substring(hex.length - 6) : hex).toUpperCase()}';
}
