import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/format.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../admin_providers.dart';
import '../admin_shell.dart';
import '../row_card.dart';
import '../../core/onboarding/documents.dart';
import '../../core/widgets/actions.dart';
import 'review_dialog.dart';

const _tabs = ['pharmacies', 'doctors', 'labs'];

/// Verify and approve partners; suspend those already live.
class ApprovalsScreen extends ConsumerStatefulWidget {
  const ApprovalsScreen({super.key, this.tab});
  final String? tab;

  @override
  ConsumerState<ApprovalsScreen> createState() => _ApprovalsScreenState();
}

class _ApprovalsScreenState extends ConsumerState<ApprovalsScreen> {
  String _status = 'pending';

  @override
  Widget build(BuildContext context) {
    final initial = _tabs.indexOf(widget.tab ?? '').clamp(0, 2);
    return DefaultTabController(
      key: ValueKey(initial),
      initialIndex: initial,
      length: 3,
      child: AdminPage(
        title: 'Approvals',
        subtitle: 'Check each licence with the issuing body before approving',
        child: Column(
          children: [
            PillTabs(labels: const ['Pharmacies', 'Doctors', 'Labs'], onTap: (i) => context.go('/approvals?tab=${_tabs[i]}')),
            FilterChips<String>(
              options: const [
                ('pending', 'To verify'),
                ('needs_changes', 'Changes requested'),
                ('active', 'Live'),
                ('suspended', 'Suspended'),
                ('rejected', 'Not approved'),
              ],
              selected: _status,
              onSelected: (v) => setState(() => _status = v),
            ),
            Expanded(
              child: TabBarView(
                children: [
                  _Pharmacies(status: _status),
                  _Doctors(status: _status),
                  _Labs(status: _status),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }
}

class _Pharmacies extends ConsumerWidget {
  const _Pharmacies({required this.status});
  final String status;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final api = ref.read(apiClientProvider);
    void refresh() {
      ref.invalidate(pharmaciesQueueProvider);
      ref.invalidate(metricsProvider);
    }

    return asyncList(
      ref.watch(pharmaciesQueueProvider(status)),
      retry: refresh,
      empty: status == 'pending' ? 'No pharmacies waiting for verification' : 'None',
      data: (list) => ListView(
        padding: const EdgeInsets.fromLTRB(24, 16, 24, 32),
        children: [
          for (final p in list)
            Padding(
              padding: const EdgeInsets.only(bottom: 12),
              child: SurfaceCard(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Row(
                      children: [
                        Expanded(child: Text(p.name, style: context.text.titleMedium)),
                        Text('Applied ${watDate(p.createdAt)}', style: TextStyle(color: context.colors.muted, fontSize: 12)),
                      ],
                    ),
                    const SizedBox(height: 8),
                    Fact('CAC number', p.cac),
                    Fact('PCN premises licence', p.pcnPremises),
                    Fact('Superintendent', '${p.superintendent} (PCN ${p.superintendentPcn})'),
                    Fact('Phone', p.phone),
                    Fact('Address', [p.address, if (p.area.isNotEmpty) p.area].join(', ')),
                    Fact('Location', '${p.lat.toStringAsFixed(5)}, ${p.lng.toStringAsFixed(5)}'),
                    Fact('Hours', p.open24h ? 'Open 24 hours' : 'Regular hours'),
                    ReviewDocuments(ownerKind: 'pharmacy', ownerId: p.id),
                    if (p.reviewReason != null && p.status != 'active') Fact('Reviewer note', p.reviewReason),
                    Fact('Payout account', p.payout == null ? 'None yet. Payments are held by Shifa.' : p.payout!.text),
                    const SizedBox(height: 8),
                    Wrap(
                      spacing: 8,
                      children: [
                        if (p.status != 'active' && p.status != 'rejected')
                          FilledButton(
                            style: compactButton,
                            onPressed: () async {
                              if (!await confirm(
                                context,
                                title: 'Approve ${p.name}?',
                                body: 'It goes live for patients and the owner can start taking orders.',
                                checkbox: 'I checked the CAC registration, the PCN premises licence and the superintendent\'s PCN registration.',
                                yes: 'Continue',
                              )) {
                                {
                                  return;
                                }
                              }
                              if (!context.mounted) return;
                              const sub = '';
                              await runAction(
                                context,
                                () => api.post<void>('/admin/pharmacies/${p.id}/approve', body: {'gatewaySubaccount': sub.isEmpty ? null : sub}),
                                '${p.name} is live',
                                after: refresh,
                              );
                            },
                            child: Text(p.status == 'suspended' ? 'Reinstate' : 'Approve'),
                          ),
                        if (p.status == 'pending' || p.status == 'needs_changes')
                          OutlinedButton(
                            key: Key('request-changes-${p.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              final answer = await askReview(
                                context,
                                title: 'Send ${p.name} back?',
                                lead: 'They are messaged this note, can fix it, and send the application back to you.',
                                confirm: 'Send back',
                                documentKinds: const ['cac_certificate', 'pcn_premises_licence', 'superintendent_licence'],
                              );
                              if (answer == null || !context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>(
                                  '/admin/pharmacies/${p.id}/request-changes',
                                  body: {'reason': answer.reason, 'documentKinds': answer.documents},
                                ),
                                'Sent back to the applicant',
                                after: refresh,
                              );
                            },
                            child: const Text('Request changes'),
                          ),
                        if (p.status == 'pending' || p.status == 'needs_changes')
                          OutlinedButton(
                            key: Key('reject-${p.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              final answer = await askReview(
                                context,
                                title: 'Turn down ${p.name}?',
                                lead: 'This closes the application. The applicant is messaged the reason.',
                                confirm: 'Turn down',
                              );
                              if (answer == null || !context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>('/admin/pharmacies/${p.id}/reject', body: {'reason': answer.reason}),
                                'Application closed',
                                after: refresh,
                              );
                            },
                            child: const Text('Turn down'),
                          ),
                        if (p.status == 'rejected')
                          OutlinedButton(
                            key: Key('reopen-${p.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              final answer = await askReview(
                                context,
                                title: 'Reopen ${p.name}?',
                                lead: 'It goes back to the applicant as "changes requested", with this note, so they can fix it and send it again.',
                                confirm: 'Reopen',
                              );
                              if (answer == null || !context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>('/admin/pharmacies/${p.id}/reopen', body: {'reason': answer.reason}),
                                'Reopened',
                                after: refresh,
                              );
                            },
                            child: const Text('Reopen'),
                          ),
                        if (p.payout?.held ?? false)
                          OutlinedButton(
                            key: Key('accept-name-${p.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              if (!await confirm(
                                context,
                                title: 'Accept this account name?',
                                body:
                                    'The bank holds it as "${p.payout!.accountName}", which does not look like ${p.name}. Payments will be sent to it.',
                                yes: 'Accept',
                              )) {
                                return;
                              }
                              if (!context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>('/admin/pharmacies/${p.id}/payout-account/accept-name'),
                                'Account accepted',
                                after: refresh,
                              );
                            },
                            child: const Text('Accept account name'),
                          ),
                        if (p.status == 'active')
                          OutlinedButton(
                            style: compactOutlined,
                            onPressed: () async {
                              final reason = await askText(
                                context,
                                title: 'Suspend ${p.name}?',
                                label: 'Reason (kept in the audit log)',
                                minLength: 5,
                                confirm: 'Suspend',
                              );
                              if (reason == null || !context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>('/admin/pharmacies/${p.id}/suspend', body: {'reason': reason}),
                                'Suspended',
                                after: refresh,
                              );
                            },
                            child: const Text('Suspend'),
                          ),
                      ],
                    ),
                  ],
                ),
              ),
            ),
        ],
      ),
    );
  }
}

class _Doctors extends ConsumerWidget {
  const _Doctors({required this.status});
  final String status;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final api = ref.read(apiClientProvider);
    void refresh() {
      ref.invalidate(doctorsQueueProvider);
      ref.invalidate(metricsProvider);
    }

    return asyncList(
      ref.watch(doctorsQueueProvider(status)),
      retry: refresh,
      empty: status == 'pending' ? 'No doctors waiting for verification' : 'None',
      data: (list) => ListView(
        padding: const EdgeInsets.fromLTRB(24, 16, 24, 32),
        children: [
          for (final d in list)
            Padding(
              padding: const EdgeInsets.only(bottom: 12),
              child: SurfaceCard(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Row(
                      children: [
                        Expanded(child: Text(d.name, style: context.text.titleMedium)),
                        Text('Applied ${watDate(d.createdAt)}', style: TextStyle(color: context.colors.muted, fontSize: 12)),
                      ],
                    ),
                    const SizedBox(height: 8),
                    Fact('MDCN folio', d.folio),
                    Fact('Specialty', d.specialty),
                    Fact('Facility', d.facility),
                    Fact('Languages', d.languages.join(', ')),
                    Fact('Consult fee', naira(d.feeKobo)),
                    Fact('Phone', d.phone),
                    if (d.bio != null) Fact('About', d.bio),
                    ReviewDocuments(ownerKind: 'doctor', ownerId: d.id),
                    if (d.reviewReason != null && d.status != 'active') Fact('Reviewer note', d.reviewReason),
                    Fact('Payout account', d.payout == null ? 'None yet. Payments are held by Shifa.' : d.payout!.text),
                    const SizedBox(height: 8),
                    Wrap(
                      spacing: 8,
                      children: [
                        if (d.status != 'active' && d.status != 'rejected')
                          FilledButton(
                            style: compactButton,
                            onPressed: () async {
                              if (!await confirm(
                                context,
                                title: 'Approve ${d.name}?',
                                body: 'They can set availability and patients can book them.',
                                checkbox: 'I found folio ${d.folio} on the MDCN register under this name, with a current practising licence.',
                                yes: 'Continue',
                              )) {
                                {
                                  return;
                                }
                              }
                              if (!context.mounted) return;
                              const sub = '';
                              await runAction(
                                context,
                                () => api.post<void>(
                                  '/admin/doctors/${d.id}/approve',
                                  body: {'mdcnVerified': true, 'gatewaySubaccount': sub.isEmpty ? null : sub},
                                ),
                                '${d.name} is live',
                                after: refresh,
                              );
                            },
                            child: Text(d.status == 'suspended' ? 'Reinstate' : 'Approve'),
                          ),
                        if (d.status == 'pending' || d.status == 'needs_changes')
                          OutlinedButton(
                            key: Key('request-changes-${d.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              final answer = await askReview(
                                context,
                                title: 'Send ${d.name} back?',
                                lead: 'They are messaged this note, can fix it, and send the application back to you.',
                                confirm: 'Send back',
                                documentKinds: const ['mdcn_licence', 'practising_certificate', 'id_document'],
                              );
                              if (answer == null || !context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>(
                                  '/admin/doctors/${d.id}/request-changes',
                                  body: {'reason': answer.reason, 'documentKinds': answer.documents},
                                ),
                                'Sent back to the applicant',
                                after: refresh,
                              );
                            },
                            child: const Text('Request changes'),
                          ),
                        if (d.status == 'pending' || d.status == 'needs_changes')
                          OutlinedButton(
                            key: Key('reject-${d.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              final answer = await askReview(
                                context,
                                title: 'Turn down ${d.name}?',
                                lead: 'This closes the application. The applicant is messaged the reason.',
                                confirm: 'Turn down',
                              );
                              if (answer == null || !context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>('/admin/doctors/${d.id}/reject', body: {'reason': answer.reason}),
                                'Application closed',
                                after: refresh,
                              );
                            },
                            child: const Text('Turn down'),
                          ),
                        if (d.status == 'rejected')
                          OutlinedButton(
                            key: Key('reopen-${d.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              final answer = await askReview(
                                context,
                                title: 'Reopen ${d.name}?',
                                lead: 'It goes back to the applicant as "changes requested", with this note, so they can fix it and send it again.',
                                confirm: 'Reopen',
                              );
                              if (answer == null || !context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>('/admin/doctors/${d.id}/reopen', body: {'reason': answer.reason}),
                                'Reopened',
                                after: refresh,
                              );
                            },
                            child: const Text('Reopen'),
                          ),
                        if (d.payout?.held ?? false)
                          OutlinedButton(
                            key: Key('accept-name-${d.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              if (!await confirm(
                                context,
                                title: 'Accept this account name?',
                                body:
                                    'The bank holds it as "${d.payout!.accountName}", which does not look like ${d.name}. Payments will be sent to it.',
                                yes: 'Accept',
                              )) {
                                return;
                              }
                              if (!context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>('/admin/doctors/${d.id}/payout-account/accept-name'),
                                'Account accepted',
                                after: refresh,
                              );
                            },
                            child: const Text('Accept account name'),
                          ),
                        if (d.status == 'active')
                          OutlinedButton(
                            style: compactOutlined,
                            onPressed: () async {
                              if (!await confirm(
                                context,
                                title: 'Suspend ${d.name}?',
                                body: 'They can no longer be booked or sign in as a doctor.',
                                yes: 'Suspend',
                              )) {
                                return;
                              }
                              if (!context.mounted) return;
                              await runAction(context, () => api.post<void>('/admin/doctors/${d.id}/suspend'), 'Suspended', after: refresh);
                            },
                            child: const Text('Suspend'),
                          ),
                      ],
                    ),
                  ],
                ),
              ),
            ),
        ],
      ),
    );
  }
}

class _Labs extends ConsumerWidget {
  const _Labs({required this.status});
  final String status;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final api = ref.read(apiClientProvider);
    void refresh() {
      ref.invalidate(labsQueueProvider);
      ref.invalidate(metricsProvider);
    }

    return asyncList(
      ref.watch(labsQueueProvider(status)),
      retry: refresh,
      empty: status == 'pending' ? 'No labs waiting for verification' : 'None',
      data: (list) => ListView(
        padding: const EdgeInsets.fromLTRB(24, 16, 24, 32),
        children: [
          for (final l in list)
            Padding(
              padding: const EdgeInsets.only(bottom: 12),
              child: SurfaceCard(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Row(
                      children: [
                        Expanded(child: Text(l.name, style: context.text.titleMedium)),
                        Text('Applied ${watDate(l.createdAt)}', style: TextStyle(color: context.colors.muted, fontSize: 12)),
                      ],
                    ),
                    const SizedBox(height: 8),
                    Fact('MLSCN licence', l.licence),
                    Fact('Address', l.address),
                    Fact('Phone', l.phone),
                    Fact('Home collection', l.homeCollection ? 'Yes' : 'No'),
                    ReviewDocuments(ownerKind: 'lab', ownerId: l.id),
                    if (l.reviewReason != null && l.status != 'active') Fact('Reviewer note', l.reviewReason),
                    Fact('Payout account', l.payout == null ? 'None yet. Payments are held by Shifa.' : l.payout!.text),
                    const SizedBox(height: 8),
                    Wrap(
                      spacing: 8,
                      children: [
                        if (l.status != 'active' && l.status != 'rejected')
                          FilledButton(
                            style: compactButton,
                            onPressed: () async {
                              if (!await confirm(
                                context,
                                title: 'Approve ${l.name}?',
                                body: 'Its tests become bookable and its staff can manage bookings.',
                                checkbox: 'I checked MLSCN licence ${l.licence} for this laboratory.',
                                yes: 'Continue',
                              )) {
                                {
                                  return;
                                }
                              }
                              if (!context.mounted) return;
                              const sub = '';
                              await runAction(
                                context,
                                () => api.post<void>(
                                  '/admin/labs/${l.id}/approve',
                                  body: {'licenceVerified': true, 'gatewaySubaccount': sub.isEmpty ? null : sub},
                                ),
                                '${l.name} is live',
                                after: refresh,
                              );
                            },
                            child: Text(l.status == 'suspended' ? 'Reinstate' : 'Approve'),
                          ),
                        if (l.status == 'pending' || l.status == 'needs_changes')
                          OutlinedButton(
                            key: Key('request-changes-${l.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              final answer = await askReview(
                                context,
                                title: 'Send ${l.name} back?',
                                lead: 'They are messaged this note, can fix it, and send the application back to you.',
                                confirm: 'Send back',
                                documentKinds: const ['mlscn_licence', 'cac_certificate', 'lead_scientist_licence'],
                              );
                              if (answer == null || !context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>(
                                  '/admin/labs/${l.id}/request-changes',
                                  body: {'reason': answer.reason, 'documentKinds': answer.documents},
                                ),
                                'Sent back to the applicant',
                                after: refresh,
                              );
                            },
                            child: const Text('Request changes'),
                          ),
                        if (l.status == 'pending' || l.status == 'needs_changes')
                          OutlinedButton(
                            key: Key('reject-${l.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              final answer = await askReview(
                                context,
                                title: 'Turn down ${l.name}?',
                                lead: 'This closes the application. The applicant is messaged the reason.',
                                confirm: 'Turn down',
                              );
                              if (answer == null || !context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>('/admin/labs/${l.id}/reject', body: {'reason': answer.reason}),
                                'Application closed',
                                after: refresh,
                              );
                            },
                            child: const Text('Turn down'),
                          ),
                        if (l.status == 'rejected')
                          OutlinedButton(
                            key: Key('reopen-${l.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              final answer = await askReview(
                                context,
                                title: 'Reopen ${l.name}?',
                                lead: 'It goes back to the applicant as "changes requested", with this note, so they can fix it and send it again.',
                                confirm: 'Reopen',
                              );
                              if (answer == null || !context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>('/admin/labs/${l.id}/reopen', body: {'reason': answer.reason}),
                                'Reopened',
                                after: refresh,
                              );
                            },
                            child: const Text('Reopen'),
                          ),
                        if (l.payout?.held ?? false)
                          OutlinedButton(
                            key: Key('accept-name-${l.id}'),
                            style: compactOutlined,
                            onPressed: () async {
                              if (!await confirm(
                                context,
                                title: 'Accept this account name?',
                                body:
                                    'The bank holds it as "${l.payout!.accountName}", which does not look like ${l.name}. Payments will be sent to it.',
                                yes: 'Accept',
                              )) {
                                return;
                              }
                              if (!context.mounted) return;
                              await runAction(
                                context,
                                () => api.post<void>('/admin/labs/${l.id}/payout-account/accept-name'),
                                'Account accepted',
                                after: refresh,
                              );
                            },
                            child: const Text('Accept account name'),
                          ),
                        if (l.status == 'active')
                          OutlinedButton(
                            style: compactOutlined,
                            onPressed: () async {
                              if (!await confirm(context, title: 'Suspend ${l.name}?', body: 'Its tests can no longer be booked.', yes: 'Suspend')) {
                                return;
                              }
                              if (!context.mounted) return;
                              await runAction(context, () => api.post<void>('/admin/labs/${l.id}/suspend'), 'Suspended', after: refresh);
                            },
                            child: const Text('Suspend'),
                          ),
                      ],
                    ),
                  ],
                ),
              ),
            ),
        ],
      ),
    );
  }
}
