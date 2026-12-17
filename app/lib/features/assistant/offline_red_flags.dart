/// On-device deterministic red-flag emergency detector used ONLY when the API is unreachable offline.
/// Never suppresses or diagnoses; mirrors the server's core emergency categories across 5 languages.
class OfflineEmergencyAlert {
  const OfflineEmergencyAlert({required this.category, required this.advice, required this.numbers});
  final String category;
  final String advice;
  final List<String> numbers;
}

class OfflineRedFlags {
  static const _diacritics = <String, String>{
    'á': 'a', 'à': 'a', 'â': 'a', 'ä': 'a', 'ã': 'a', 'ā': 'a',
    'é': 'e', 'è': 'e', 'ê': 'e', 'ë': 'e', 'ē': 'e', 'ẹ': 'e',
    'í': 'i', 'ì': 'i', 'î': 'i', 'ï': 'i', 'ī': 'i', 'ị': 'i',
    'ó': 'o', 'ò': 'o', 'ô': 'o', 'ö': 'o', 'õ': 'o', 'ō': 'o', 'ọ': 'o',
    'ú': 'u', 'ù': 'u', 'û': 'u', 'ü': 'u', 'ū': 'u', 'ụ': 'u',
    'ń': 'n', 'ǹ': 'n', 'ñ': 'n', 'ṅ': 'n',
    'ṣ': 's', 'ś': 's',
    'ɓ': 'b', 'ɗ': 'd', 'ƙ': 'k', 'ƴ': 'y',
    '’': "'", '‘': "'",
  };

  static final _combiningMarks = RegExp(r'[\u0300-\u036f\u1ab0-\u1aff\u1dc0-\u1dff\u0323\u0301\u0300]');

  static String normalize(String input) {
    final lower = input.toLowerCase();
    final sb = StringBuffer();
    for (final rune in lower.runes) {
      final ch = String.fromCharCode(rune);
      if (_combiningMarks.hasMatch(ch)) continue;
      sb.write(_diacritics[ch] ?? ch);
    }
    return sb.toString().replaceAll(RegExp(r'\s+'), ' ').trim();
  }

  static final _rules = <(String category, RegExp pattern, String advice)>[
    (
      'pregnancy',
      RegExp(r'\b((pregnan\w*|get\s+belle|mai\s+ciki|aboyun|di\s+ime).*(bleed\w*|blood|jini|eje|obara|seizur\w*|convuls\w*|giri|farfadiya))\b'),
      'Offline safety check: bleeding, fits or severe pain in pregnancy are emergencies. Go to the nearest maternity emergency unit now.',
    ),
    (
      'child_fever',
      RegExp(r'\b((baby|child|infant|pikin|yaro|omo|nwatakiri)\w*.*(convuls\w*|fits?\b|seizur\w*|giri|farfadiya|na[- ]?ama\s+akwukwo|stiff\s+neck|not\s+waking))\b'),
      'Offline safety check: a child with convulsions, stiff neck, or unresponsiveness needs immediate emergency care.',
    ),
    (
      'anaphylaxis',
      RegExp(r'\b(swollen\s+(tongue|throat|lips)|throat\s+(is\s+)?closing|(tongue|throat)\s+dey\s+swell|harshe\s+ya\s+kumbura|ahon\s+n\s+wu|ire\s+zara\s+aza)\b'),
      'Offline safety check: swelling of the tongue, lips or throat can be severe anaphylaxis. Seek emergency care right away.',
    ),
    (
      'self_harm',
      RegExp(r'\b(kill\s+myself|end\s+my\s+life|suicid\w*|want\s+to\s+die|kashe\s+kaina|pa\s+ara\s+mi|igbu\s+onwe\s+m)\b'),
      'Offline safety check: you matter and help is available. Please call your local emergency line or go to the nearest hospital immediately.',
    ),
    (
      'poisoning',
      RegExp(r'\b(overdose|swallowed\s+(poison|bleach|kerosene|sniper)|(drink|mu|sha|nuru)\s+(sniper|otapiapia|guba|majele|nsi)|too\s+many\s+(pills|tablets))\b'),
      'Offline safety check: possible poisoning or overdose. Do not induce vomiting; take the container to the nearest emergency room now.',
    ),
    (
      'cardiac',
      RegExp(r'\b((crushing\s+)?chest\s+(pain|tightness|pressure)|my\s+chest\s+dey\s+pain|ciwon\s+kirji|aya\s+mi\s+n\s+ro|obi\s+na[- ]?egbu\s+m\s+mgbu)\b'),
      'Offline safety check: chest pain can be a heart emergency. Stop, sit down, and call emergency services or go to a hospital immediately.',
    ),
    (
      'stroke',
      RegExp(r'\b(face\s+(is\s+)?drooping|slurred\s+speech|shanyewar\s+jiki|fuska\s+ta\s+karkace|oju\s+(re|mi)\s+ti\s+wo|ihu\s+gbagoro\s+agbago)\b'),
      'Offline safety check: signs of a possible stroke require immediate emergency care. Go to an emergency unit now.',
    ),
    (
      'breathing',
      RegExp(r"\b((can'?t|cannot|hard\s+to|no\s+fit|apughi|enweghi\s+ike)\s+(breathe|iku\s+ume)|ba\s+(ya|ta|na)\s+iya\s+numfashi|ko\s+le\s+mi|mi\s+o\s+le\s+mi|choking)\b"),
      'Offline safety check: severe difficulty breathing is an emergency. Call your emergency line or go to the nearest emergency room now.',
    ),
    (
      'bleeding',
      RegExp(r'\b(heavy\s+bleeding|uncontrolled\s+bleeding|blood\s+dey\s+comot|zubar\s+jini|eje\s+n\s+jade|obara\s+na[- ]?agba|vomit(ing)?\s+blood)\b'),
      'Offline safety check: heavy bleeding requires urgent emergency care. Apply firm pressure to external wounds and go to a hospital now.',
    ),
    (
      'unconscious',
      RegExp(r'\b(unconscious|unresponsive|not\s+waking\s+up|(ya|ta)\s+suma|o\s+daku|dara\s+mba)\b'),
      'Offline safety check: an unresponsive person needs immediate emergency help. Call emergency services and check breathing.',
    ),
  ];

  static OfflineEmergencyAlert? detect(String text, {List<String> numbers = const ['112']}) {
    final norm = normalize(text);
    if (norm.isEmpty) return null;
    for (final (category, rx, advice) in _rules) {
      if (rx.hasMatch(norm)) {
        return OfflineEmergencyAlert(
          category: category,
          advice: advice,
          numbers: numbers.isEmpty ? const ['112'] : numbers,
        );
      }
    }
    return null;
  }
}
