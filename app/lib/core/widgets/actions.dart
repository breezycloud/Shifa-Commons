import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../api/api_error.dart';
import '../theme/tokens.dart';
import 'widgets.dart';

/// Runs an API action, shows [done] or the API's message, then [after] (usually invalidating a list).
Future<bool> runAction(BuildContext context, Future<void> Function() action, String done, {void Function()? after}) async {
  try {
    await action();
    if (context.mounted) showMessage(context, done);
    return true;
  } on ApiException catch (e) {
    if (context.mounted) showMessage(context, e.message);
    return false;
  } finally {
    after?.call();
  }
}

/// A yes/no confirmation for actions with consequences (approve, suspend, refund).
Future<bool> confirm(BuildContext context, {required String title, required String body, required String yes, String? checkbox}) async {
  var ticked = checkbox == null;
  return await showDialog<bool>(
        context: context,
        builder: (ctx) => StatefulBuilder(
          builder: (ctx, set) => AlertDialog(
            title: Text(title),
            content: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(body),
                if (checkbox != null)
                  CheckboxListTile(
                    contentPadding: EdgeInsets.zero,
                    controlAffinity: ListTileControlAffinity.leading,
                    value: ticked,
                    onChanged: (v) => set(() => ticked = v ?? false),
                    title: Text(checkbox),
                  ),
              ],
            ),
            actions: [
              TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Back')),
              FilledButton(style: compactButton, onPressed: ticked ? () => Navigator.pop(ctx, true) : null, child: Text(yes)),
            ],
          ),
        ),
      ) ??
      false;
}

class Fact extends StatelessWidget {
  const Fact(this.label, this.value, {super.key});
  final String label;
  final String? value;

  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.symmetric(vertical: 3),
    child: Row(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        SizedBox(
          width: 170,
          child: Text(label, style: TextStyle(color: context.colors.muted)),
        ),
        Expanded(child: SelectableText(value == null || value!.isEmpty ? '—' : value!)),
      ],
    ),
  );
}

/// Common list states with a retry.
Widget asyncList<T>(AsyncValue<List<T>> value, {required VoidCallback retry, required String empty, required Widget Function(List<T> items) data}) =>
    value.when(
      skipLoadingOnRefresh: true,
      loading: () => const LoadingView(),
      error: (e, _) => MessageView(icon: Icons.wifi_off_rounded, title: ApiException.from(e).message, actionLabel: 'Try again', onAction: retry),
      data: (items) => items.isEmpty ? MessageView(icon: Icons.check_circle_outline_rounded, title: empty) : data(items),
    );
