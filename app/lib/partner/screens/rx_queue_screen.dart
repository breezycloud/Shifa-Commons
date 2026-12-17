import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../partner_providers.dart';

/// Prescriptions patients sent to this pharmacy, oldest first.
class RxQueueScreen extends ConsumerStatefulWidget {
  const RxQueueScreen({super.key, required this.pharmacyId});
  final String pharmacyId;

  @override
  ConsumerState<RxQueueScreen> createState() => _RxQueueScreenState();
}

class _RxQueueScreenState extends ConsumerState<RxQueueScreen> {
  Timer? _poll;

  @override
  void initState() {
    super.initState();
    _poll = Timer.periodic(const Duration(seconds: 30), (_) => ref.invalidate(rxQueueProvider(widget.pharmacyId)));
  }

  @override
  void dispose() {
    _poll?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final canReview = ref.watch(pharmacyProvider(widget.pharmacyId)).value?.canReviewRx ?? false;
    return ref
        .watch(rxQueueProvider(widget.pharmacyId))
        .when(
          skipLoadingOnRefresh: true,
          loading: () => const LoadingView(),
          error: (e, _) => MessageView(
            icon: Icons.wifi_off_rounded,
            title: ApiException.from(e).message,
            actionLabel: 'Try again',
            onAction: () => ref.invalidate(rxQueueProvider(widget.pharmacyId)),
          ),
          data: (list) => list.isEmpty
              ? const MessageView(
                  icon: Icons.document_scanner_outlined,
                  title: 'No prescriptions waiting',
                  body: 'When a patient sends a prescription to this pharmacy, it appears here for a pharmacist to review.',
                )
              : ListView(
                  padding: const EdgeInsets.fromLTRB(16, 12, 16, 24),
                  children: [
                    if (!canReview)
                      Padding(
                        padding: const EdgeInsets.only(bottom: 12),
                        child: Text('Only a pharmacist can approve prescriptions. You can view them.', style: TextStyle(color: c.muted)),
                      ),
                    for (final rx in list)
                      Padding(
                        padding: const EdgeInsets.only(bottom: 10),
                        child: SurfaceCard(
                          onTap: () => context.go('/p/${widget.pharmacyId}/prescriptions/${rx.id}'),
                          child: Row(
                            children: [
                              Icon(Icons.description_outlined, color: c.muted),
                              const SizedBox(width: 12),
                              Expanded(
                                child: Column(
                                  crossAxisAlignment: CrossAxisAlignment.start,
                                  children: [
                                    Text('Received ${ago(rx.createdAt)}', style: context.text.titleMedium),
                                    if (rx.forLabel != null) Text('For ${rx.forLabel}', style: const TextStyle(fontWeight: FontWeight.w600)),
                                    Text(
                                      rx.patientNote?.isNotEmpty == true ? '"${rx.patientNote}"' : 'No note from the patient',
                                      style: TextStyle(color: c.muted, fontSize: 13),
                                      maxLines: 2,
                                      overflow: TextOverflow.ellipsis,
                                    ),
                                  ],
                                ),
                              ),
                              StatusPill(rx.status == 'in_review' ? 'In review' : 'New', tone: rx.status == 'in_review' ? Tone.info : Tone.warn),
                            ],
                          ),
                        ),
                      ),
                  ],
                ),
        );
  }
}
