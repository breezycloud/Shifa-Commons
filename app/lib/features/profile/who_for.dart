import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import 'profile_providers.dart';

/// "Who is this for?" on a booking or order: the patient, or someone on their list (Profile → People you care for).
/// Shows nothing until the patient has added someone. [value] is the dependant's id, or null for the patient.
class WhoIsItFor extends ConsumerWidget {
  const WhoIsItFor({super.key, required this.value, required this.onChanged, required this.hint});
  final String? value;
  final ValueChanged<String?> onChanged;

  /// Who sees the choice, e.g. "The doctor sees who the consult is for."
  final String hint;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final people = ref.watch(dependantsProvider).value ?? const [];
    if (people.isEmpty) return const SizedBox.shrink();
    return Padding(
      padding: const EdgeInsets.only(bottom: 16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          const SectionHeader('Who is this for?'),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              ChoiceChip(key: const Key('for-me'), label: const Text('Me'), selected: value == null, onSelected: (_) => onChanged(null)),
              for (final p in people)
                ChoiceChip(
                  key: Key('for-${p.id}'),
                  label: Text('${p.fullName} (${p.relationship.toLowerCase()})'),
                  selected: value == p.id,
                  onSelected: (_) => onChanged(p.id),
                ),
            ],
          ),
          const SizedBox(height: 6),
          Text(hint, style: TextStyle(color: context.colors.muted)),
        ],
      ),
    );
  }
}
