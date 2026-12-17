import 'dart:math';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:intl/intl.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/session.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/widgets.dart';
import '../admin_models.dart';
import '../row_card.dart';
import '../admin_providers.dart';
import '../admin_shell.dart';
import '../../core/widgets/actions.dart';
import 'support_screen.dart';

const _tabs = ['refunds', 'webhooks', 'reconciliation', 'vouchers', 'provider'];

/// Money that did not flow as expected: refunds, provider webhooks, reconciliation, NGO vouchers, and gateway setup.
/// The platform admin (not finance) also chooses which payment provider is on.
class PaymentsScreen extends ConsumerWidget {
  const PaymentsScreen({super.key, this.tab});
  final String? tab;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final isAdmin = ref.watch(meProvider).value?.roles.contains(StaffRoles.admin) ?? false;
    final length = isAdmin ? 5 : 4;
    final initial = _tabs.indexOf(tab ?? '').clamp(0, length - 1);
    return DefaultTabController(
      key: ValueKey((initial, length)),
      initialIndex: initial,
      length: length,
      child: AdminPage(
        title: 'Payments',
        subtitle: 'Refunds, webhooks, reconciliation, program subsidy vouchers, and gateway settings',
        child: Column(
          children: [
            PillTabs(
              labels: ['Refunds', 'Webhooks', 'Reconciliation', 'Vouchers', if (isAdmin) 'Provider'],
              onTap: (i) => context.go('/payments?tab=${_tabs[i]}'),
            ),
            Expanded(
              child: TabBarView(children: [const _Refunds(), const _Webhooks(), const _Reconciliation(), const _Vouchers(), if (isAdmin) const _Provider()]),
            ),
          ],
        ),
      ),
    );
  }
}

class _Refunds extends ConsumerStatefulWidget {
  const _Refunds();

  @override
  ConsumerState<_Refunds> createState() => _RefundsState();
}

class _RefundsState extends ConsumerState<_Refunds> {
  String _status = '';

  @override
  Widget build(BuildContext context) {
    final api = ref.read(apiClientProvider);
    void refresh() => ref.invalidate(refundsProvider);
    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(24, 12, 24, 4),
          child: Align(
            alignment: Alignment.centerLeft,
            child: SegmentedButton<String>(
              segments: const [
                ButtonSegment(value: '', label: Text('Not confirmed')),
                ButtonSegment(value: 'failed', label: Text('Failed')),
                ButtonSegment(value: 'succeeded', label: Text('Refunded')),
              ],
              selected: {_status},
              onSelectionChanged: (s) => setState(() => _status = s.first),
            ),
          ),
        ),
        Expanded(
          child: asyncList<RefundRow>(
            ref.watch(refundsProvider(_status)),
            retry: refresh,
            empty: _status == 'failed' ? 'No failed refunds' : 'Nothing here',
            data: (list) => ListView.separated(
              padding: const EdgeInsets.fromLTRB(24, 8, 24, 32),
              itemCount: list.length,
              separatorBuilder: (_, _) => const SizedBox(height: 8),
              itemBuilder: (_, i) {
                final r = list[i];
                return RowCard(
                  title: Text(
                    '${naira(r.amountKobo)} · ${r.kind == 'order' ? 'Order ${orderRef(r.payableId)}' : '${r.kind} ${orderRef(r.payableId)}'}',
                  ),
                  subtitle: Text([r.reason, watDateTime(r.createdAt), if (r.lastError != null) 'Provider said: ${r.lastError}'].join(' · ')),
                  trailing: Wrap(
                    spacing: 8,
                    crossAxisAlignment: WrapCrossAlignment.center,
                    children: [
                      StatusPill(humanStatus(r.status), tone: StatusPill.toneFor(r.status)),
                      if (r.kind == 'order') TextButton(onPressed: () => openOrder(context, r.payableId), child: const Text('Order')),
                      if (r.status == 'failed')
                        FilledButton(
                          style: compactButton,
                          onPressed: () => runAction(
                            context,
                            () => api.post<void>('/admin/payments/refunds/${r.id}/retry'),
                            'Sent to the provider again',
                            after: () {
                              refresh();
                              ref.invalidate(metricsProvider);
                            },
                          ),
                          child: const Text('Retry'),
                        ),
                    ],
                  ),
                );
              },
            ),
          ),
        ),
      ],
    );
  }
}

class _Webhooks extends ConsumerWidget {
  const _Webhooks();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final api = ref.read(apiClientProvider);
    void refresh() => ref.invalidate(failedWebhooksProvider);
    return asyncList<FailedWebhook>(
      ref.watch(failedWebhooksProvider),
      retry: refresh,
      empty: 'Every webhook from the provider was processed',
      data: (list) => ListView.separated(
        padding: const EdgeInsets.fromLTRB(24, 16, 24, 32),
        itemCount: list.length,
        separatorBuilder: (_, _) => const SizedBox(height: 8),
        itemBuilder: (_, i) {
          final w = list[i];
          return RowCard(
            title: Text(w.eventKey),
            subtitle: Text('${watDateTime(w.receivedAt)}${w.error == null ? ' · not processed yet' : ' · ${w.error}'}'),
            trailing: FilledButton(
              style: compactButton,
              onPressed: () => runAction(context, () => api.post<void>('/admin/payments/webhooks/${w.id}/reprocess'), 'Processed', after: refresh),
              child: const Text('Process again'),
            ),
          );
        },
      ),
    );
  }
}

class _Reconciliation extends ConsumerWidget {
  const _Reconciliation();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final api = ref.read(apiClientProvider);
    void refresh() {
      ref.invalidate(reconIssuesProvider);
      ref.invalidate(metricsProvider);
    }

    Future<void> runDay() async {
      final today = watToday();
      final day = await showDatePicker(
        context: context,
        initialDate: today.subtract(const Duration(days: 1)),
        firstDate: today.subtract(const Duration(days: 365)),
        lastDate: today,
        helpText: 'Check one day against the provider',
      );
      if (day == null || !context.mounted) return;
      try {
        final r = await api.post<Map<String, dynamic>>('/admin/finance/reconciliation/${DateFormat('yyyy-MM-dd').format(day)}');
        if (context.mounted) {
          showMessage(
            context,
            '${DateFormat('d MMM').format(day)}: ${r['checked']} payments checked, ${r['issues']} issues, ${r['autoFixed']} fixed automatically.',
          );
        }
      } on ApiException catch (e) {
        if (context.mounted) showMessage(context, e.message);
      } finally {
        refresh();
      }
    }

    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(24, 12, 24, 4),
          child: Row(
            children: [
              Expanded(
                child: Text('A day is checked automatically each morning. Run one again after fixing a cause.', style: TextStyle(color: c.muted)),
              ),
              FilledButton.icon(
                style: compactButton,
                onPressed: runDay,
                icon: const Icon(Icons.fact_check_outlined),
                label: const Text('Check a day'),
              ),
            ],
          ),
        ),
        Expanded(
          child: asyncList<ReconIssue>(
            ref.watch(reconIssuesProvider),
            retry: refresh,
            empty: 'Our records match the provider',
            data: (list) => ListView.separated(
              padding: const EdgeInsets.fromLTRB(24, 8, 24, 32),
              itemCount: list.length,
              separatorBuilder: (_, _) => const SizedBox(height: 8),
              itemBuilder: (_, i) {
                final x = list[i];
                return RowCard(
                  title: Text(humanStatus(x.kind)),
                  subtitle: Text(
                    '${x.reference} · ${x.day} · ours ${x.ours == null ? '—' : naira(x.ours!)} · provider ${x.gateway == null ? '—' : naira(x.gateway!)}',
                  ),
                  trailing: OutlinedButton(
                    style: compactOutlined,
                    onPressed: () async {
                      final note = await askText(
                        context,
                        title: 'Mark as resolved',
                        label: 'How it was resolved',
                        minLength: 5,
                        maxLines: 3,
                        confirm: 'Resolve',
                      );
                      if (note == null || !context.mounted) return;
                      await runAction(
                        context,
                        () => api.post<void>('/admin/finance/reconciliation/issues/${x.id}/resolve', body: {'note': note}),
                        'Resolved',
                        after: refresh,
                      );
                    },
                    child: const Text('Resolve'),
                  ),
                );
              },
            ),
          ),
        ),
      ],
    );
  }
}

/// Which payment provider is on. Switching is the platform admin's decision: new payments, payouts and vendor accounts follow it at once,
/// while money already in motion finishes with the provider it started with.
class _Provider extends ConsumerStatefulWidget {
  const _Provider();

  @override
  ConsumerState<_Provider> createState() => _ProviderState();
}

class _ProviderState extends ConsumerState<_Provider> {
  bool _busy = false;

  Future<void> _switch(PaymentProviderState state, ({String name, String label}) to) async {
    final ok = await confirm(
      context,
      title: 'Switch to ${to.label}?',
      body:
          'From now on new payments, refunds of new payments, rider payouts and vendor payout accounts use ${to.label}.\n\n'
          '• ${state.openCheckouts} checkout(s) opened in the last 30 minutes finish on ${state.activeLabel}.\n'
          '• ${state.refundsInProgress} refund(s) in progress finish on ${state.activeLabel}.\n'
          '• Customers\' saved cards belong to ${state.activeLabel} and stop working for refills until they save a card again.\n'
          '• Vendors\' split accounts belong to ${state.activeLabel}; their payments are held by Shifa until you re-link them (the next step).',
      yes: 'Switch to ${to.label}',
      checkbox: 'I understand, and I have set ${to.label} up (keys, webhook, and its dashboard settings).',
    );
    if (!ok || !mounted) return;
    setState(() => _busy = true);
    try {
      await ref.read(apiClientProvider).put<Object?>('/admin/payments/provider', body: {'provider': to.name, 'confirm': true});
      ref.invalidate(paymentProviderProvider);
      if (mounted) showMessage(context, '${to.label} is now the payment provider.');
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _relink() async {
    setState(() => _busy = true);
    try {
      final r = await ref.read(apiClientProvider).post<Map<String, dynamic>>('/admin/payments/provider/relink-vendors');
      ref.invalidate(paymentProviderProvider);
      final failed = (r['failed'] as List).cast<Map<String, dynamic>>();
      if (!mounted) return;
      showMessage(
        context,
        failed.isEmpty ? 'Re-linked ${r['relinked']} vendor account(s).' : 'Re-linked ${r['relinked']}; ${failed.length} could not be re-linked.',
      );
      if (failed.isNotEmpty) {
        await showDialog<void>(
          context: context,
          builder: (ctx) => AlertDialog(
            title: const Text('Not re-linked'),
            content: SizedBox(
              width: 420,
              child: Column(
                mainAxisSize: MainAxisSize.min,
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  for (final f in failed) Padding(padding: const EdgeInsets.only(bottom: 6), child: Text('${f['kind']} ${f['id']}: ${f['message']}')),
                ],
              ),
            ),
            actions: [TextButton(onPressed: () => Navigator.pop(ctx), child: const Text('Close'))],
          ),
        );
      }
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final state = ref.watch(paymentProviderProvider);
    return state.when(
      loading: () => const LoadingView(),
      error: (e, _) => MessageView(
        icon: Icons.wifi_off_rounded,
        title: ApiException.from(e).message,
        actionLabel: 'Try again',
        onAction: () => ref.invalidate(paymentProviderProvider),
      ),
      data: (s) => ListView(
        padding: const EdgeInsets.fromLTRB(24, 16, 24, 32),
        children: [
          SurfaceCard(
            key: const Key('provider-card'),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  'PAYMENT PROVIDER',
                  style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600, letterSpacing: 0.9, color: c.muted),
                ),
                const SizedBox(height: 6),
                Text(
                  s.activeLabel,
                  key: const Key('provider-active'),
                  style: const TextStyle(fontSize: 26, fontWeight: FontWeight.w700),
                ),
                const SizedBox(height: 4),
                Text(
                  s.changedAt == null ? 'Set by the server\'s settings.' : 'Switched on ${watDateTime(s.changedAt!)}.',
                  style: TextStyle(color: c.muted),
                ),
                const SizedBox(height: 14),
                if (!s.canSwitch)
                  Text(
                    s.active == 'fake'
                        ? 'The test gateway is on: no real money moves. To try Paystack or Flutterwave, add their test keys below. You can then switch to them here, and back.'
                        : s.configured.length > 1
                        ? 'This server cannot be switched.'
                        : 'Only ${s.activeLabel} has working keys. To be able to switch, add the other provider\'s keys below.',
                    style: TextStyle(color: c.ink.withValues(alpha: 0.8), height: 1.4),
                  )
                else
                  Wrap(
                    spacing: 8,
                    children: [
                      for (final p in s.configured.where((p) => p.name != s.active))
                        FilledButton(
                          key: Key('switch-${p.name}'),
                          style: compactButton,
                          onPressed: _busy ? null : () => _switch(s, p),
                          child: Text('Switch to ${p.label}'),
                        ),
                    ],
                  ),
              ],
            ),
          ),
          if (s.vendorsToRelink > 0) ...[
            const SizedBox(height: 12),
            SurfaceCard(
              key: const Key('relink-card'),
              color: c.warning.withValues(alpha: 0.16),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    '${s.vendorsToRelink} vendor payout account(s) belong to the other provider',
                    style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16),
                  ),
                  const SizedBox(height: 4),
                  Text(
                    'Until they are re-linked, payments for those vendors are held by Shifa instead of being split to them. Re-linking recreates each split account at ${s.activeLabel} from the bank account the vendor already confirmed. Nobody has to type anything again.',
                    style: TextStyle(color: c.ink.withValues(alpha: 0.85), height: 1.4),
                  ),
                  const SizedBox(height: 10),
                  FilledButton(
                    key: const Key('relink-vendors'),
                    style: compactButton,
                    onPressed: _busy ? null : _relink,
                    child: const Text('Re-link vendors'),
                  ),
                ],
              ),
            ),
          ],
          const SizedBox(height: 16),
          if (s.providers.isNotEmpty) const SectionHeader('API keys'),
          if (s.providers.isNotEmpty)
            Text(
              'Keys are stored encrypted and are never shown again. Each one is checked with the provider before it is saved, and is used straight away.',
              style: TextStyle(color: c.muted, height: 1.4),
            ),
          const SizedBox(height: 8),
          for (final p in s.providers)
            Padding(
              padding: const EdgeInsets.only(bottom: 10),
              child: _KeysCard(keys: p, isActive: p.name == s.active, busy: _busy, onChanged: () => ref.invalidate(paymentProviderProvider)),
            ),
          const SizedBox(height: 16),
          const SectionHeader('What switching does'),
          Text(
            'New payments, rider payouts and vendor payout accounts use the new provider straight away. Everything already in motion stays with the provider it started on: open checkouts, refunds, payout transfers, and late webhooks from either provider.\n\n'
            'Saved cards belong to a provider, so customers save a card again for refills. Bank direct debit is only available with Paystack. Riders whose payout was saved with the other provider add their bank account again.',
            style: TextStyle(color: c.muted, height: 1.45),
          ),
        ],
      ),
    );
  }
}

/// One provider's keys: where they come from, add or replace them, remove the ones saved here, and the webhook address to give the provider.
class _KeysCard extends ConsumerWidget {
  const _KeysCard({required this.keys, required this.isActive, required this.busy, required this.onChanged});
  final ProviderKeys keys;
  final bool isActive, busy;
  final VoidCallback onChanged;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final c = context.colors;
    final api = ref.read(apiClientProvider);
    final status = !keys.configured
        ? (keys.keyHint != null ? 'Incomplete' : 'Not set up')
        : '${keys.mode == 'live' ? 'Live' : 'Test'} keys ${keys.keyHint} · ${keys.source == 'database' ? 'saved here' : 'from the server settings'}';
    return SurfaceCard(
      key: Key('keys-${keys.name}'),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Expanded(
                child: Text(keys.label, style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
              ),
              if (isActive) const StatusPill('On', tone: Tone.good),
              if (keys.configured && keys.mode == 'test') ...[const SizedBox(width: 6), const StatusPill('Test mode', tone: Tone.warn)],
            ],
          ),
          const SizedBox(height: 4),
          Text(
            status,
            key: Key('keys-status-${keys.name}'),
            style: TextStyle(color: keys.configured ? c.ink.withValues(alpha: 0.85) : c.muted),
          ),
          const SizedBox(height: 10),
          Row(
            children: [
              Expanded(
                child: SelectableText('Webhook: ${keys.webhookUrl}', style: TextStyle(color: c.muted, fontSize: 12.5)),
              ),
              IconButton(
                tooltip: 'Copy webhook address',
                visualDensity: VisualDensity.compact,
                onPressed: () async {
                  await Clipboard.setData(ClipboardData(text: keys.webhookUrl));
                  if (context.mounted) showMessage(context, 'Copied. Paste it into the ${keys.label} dashboard under webhooks.');
                },
                icon: const Icon(Icons.copy_rounded, size: 18),
              ),
            ],
          ),
          const SizedBox(height: 6),
          Wrap(
            spacing: 8,
            children: [
              OutlinedButton(
                key: Key('keys-edit-${keys.name}'),
                style: compactOutlined,
                onPressed: busy
                    ? null
                    : () async {
                        final saved = await showDialog<bool>(
                          context: context,
                          builder: (_) => _KeysDialog(keys: keys),
                        );
                        if (saved == true) onChanged();
                      },
                child: Text(keys.keyHint == null ? 'Add keys' : 'Replace keys'),
              ),
              if (keys.source == 'database')
                TextButton(
                  key: Key('keys-remove-${keys.name}'),
                  onPressed: busy
                      ? null
                      : () async {
                          if (!await confirm(
                            context,
                            title: 'Remove ${keys.label} keys?',
                            body:
                                'The keys saved here are deleted. If the server\'s settings hold keys for ${keys.label} they are used again; otherwise ${keys.label} stops working until keys are added.',
                            yes: 'Remove',
                          )) {
                            return;
                          }
                          if (!context.mounted) return;
                          await runAction(
                            context,
                            () => api.delete<void>('/admin/payments/provider/${keys.name}/keys'),
                            'Keys removed',
                            after: onChanged,
                          );
                        },
                  child: Text('Remove saved keys', style: TextStyle(color: c.danger)),
                ),
            ],
          ),
        ],
      ),
    );
  }
}

class _KeysDialog extends ConsumerStatefulWidget {
  const _KeysDialog({required this.keys});
  final ProviderKeys keys;

  @override
  ConsumerState<_KeysDialog> createState() => _KeysDialogState();
}

class _KeysDialogState extends ConsumerState<_KeysDialog> {
  final _secret = TextEditingController();
  final _hash = TextEditingController();
  bool _show = false, _saving = false;
  String? _error;

  @override
  void dispose() {
    _secret.dispose();
    _hash.dispose();
    super.dispose();
  }

  String _generate() {
    const chars = 'abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789';
    final r = Random.secure();
    return List.generate(32, (_) => chars[r.nextInt(chars.length)]).join();
  }

  Future<void> _save() async {
    final k = widget.keys;
    if (_secret.text.trim().isEmpty) return setState(() => _error = 'Paste the secret key.');
    if (k.needsWebhookSecret && _hash.text.trim().isEmpty && !k.hasWebhookSecret) {
      return setState(() => _error = 'Enter or generate a webhook secret hash.');
    }
    setState(() {
      _saving = true;
      _error = null;
    });
    try {
      await ref
          .read(apiClientProvider)
          .put<Object?>(
            '/admin/payments/provider/${k.name}/keys',
            body: {'secretKey': _secret.text.trim(), 'webhookHash': _hash.text.trim().isEmpty ? null : _hash.text.trim()},
          );
      if (mounted) Navigator.pop(context, true);
    } on ApiException catch (e) {
      if (mounted) setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final k = widget.keys;
    final c = context.colors;
    return AlertDialog(
      title: Text('${k.keyHint == null ? 'Add' : 'Replace'} ${k.label} keys'),
      content: SizedBox(
        width: 460,
        child: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                k.name == 'paystack'
                    ? 'Paste the secret key (starts with sk_test_ or sk_live_) from Paystack, Settings → API Keys. Not the public key.'
                    : 'Paste the secret key (starts with FLWSECK) from Flutterwave, Settings → API.',
                style: TextStyle(color: c.muted, height: 1.4),
              ),
              const SizedBox(height: 12),
              TextField(
                key: const Key('keys-secret'),
                controller: _secret,
                obscureText: !_show,
                autocorrect: false,
                enableSuggestions: false,
                decoration: InputDecoration(
                  labelText: 'Secret key',
                  suffixIcon: IconButton(
                    icon: Icon(_show ? Icons.visibility_off_rounded : Icons.visibility_rounded),
                    onPressed: () => setState(() => _show = !_show),
                  ),
                ),
              ),
              if (k.needsWebhookSecret) ...[
                const SizedBox(height: 12),
                TextField(
                  key: const Key('keys-hash'),
                  controller: _hash,
                  autocorrect: false,
                  enableSuggestions: false,
                  decoration: InputDecoration(
                    labelText: k.hasWebhookSecret ? 'Webhook secret hash (leave empty to keep the saved one)' : 'Webhook secret hash',
                    helperText: 'Enter the same value on the Flutterwave dashboard under Settings → Webhooks.',
                    helperMaxLines: 2,
                    suffixIcon: TextButton(
                      key: const Key('keys-generate'),
                      onPressed: () => setState(() => _hash.text = _generate()),
                      child: const Text('Generate'),
                    ),
                  ),
                ),
              ],
              if (_error != null) ...[
                const SizedBox(height: 10),
                Text(
                  _error!,
                  key: const Key('keys-error'),
                  style: TextStyle(color: c.danger, fontWeight: FontWeight.w600),
                ),
              ],
            ],
          ),
        ),
      ),
      actions: [
        TextButton(onPressed: _saving ? null : () => Navigator.pop(context, false), child: const Text('Cancel')),
        FilledButton(
          key: const Key('keys-save'),
          style: compactButton,
          onPressed: _saving ? null : _save,
          child: Text(_saving ? 'Checking with ${k.label}…' : 'Check and save'),
        ),
      ],
    );
  }
}

class _Vouchers extends ConsumerWidget {
  const _Vouchers();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final api = ref.read(apiClientProvider);
    void refresh() => ref.invalidate(vouchersProvider);
    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(24, 12, 24, 4),
          child: Row(
            children: [
              const Expanded(child: Text('Public-health and NGO sponsor vouchers applied during patient checkout.')),
              FilledButton.icon(
                key: const Key('voucher-new-btn'),
                style: compactButton,
                onPressed: () async {
                  final created = await showDialog<bool>(context: context, builder: (_) => const _CreateVoucherDialog());
                  if (created == true) refresh();
                },
                icon: const Icon(Icons.add_rounded, size: 18),
                label: const Text('Create voucher'),
              ),
            ],
          ),
        ),
        Expanded(
          child: asyncList<ProgramVoucherRow>(
            ref.watch(vouchersProvider),
            retry: refresh,
            empty: 'No subsidy vouchers created yet.',
            data: (list) => ListView.separated(
              padding: const EdgeInsets.fromLTRB(24, 12, 24, 32),
              itemCount: list.length,
              separatorBuilder: (_, _) => const SizedBox(height: 8),
              itemBuilder: (_, i) {
                final v = list[i];
                final benefit = switch (v.discountKind) {
                  'full' => '100% subsidized',
                  'percent' => '${v.value}% subsidized',
                  'fixed' => '${naira(v.value)} off',
                  _ => v.discountKind,
                };
                final uses = v.maxUses == null ? '${v.usedCount} used' : '${v.usedCount}/${v.maxUses} used';
                return RowCard(
                  title: Wrap(
                    spacing: 8,
                    crossAxisAlignment: WrapCrossAlignment.center,
                    children: [
                      Text(v.code),
                      StatusPill(v.isActive ? 'Active' : 'Inactive', tone: v.isActive ? Tone.good : Tone.neutral),
                    ],
                  ),
                  subtitle: Text('${v.programName} · $benefit · $uses · Created ${watDate(v.createdAt)}'),
                  trailing: v.isActive
                      ? OutlinedButton(
                          style: compactOutlined,
                          onPressed: () => runAction(
                            context,
                            () => api.post<void>('/admin/vouchers/${v.id}/deactivate'),
                            'Deactivated ${v.code}',
                            after: refresh,
                          ),
                          child: const Text('Deactivate'),
                        )
                      : null,
                );
              },
            ),
          ),
        ),
      ],
    );
  }
}

class _CreateVoucherDialog extends ConsumerStatefulWidget {
  const _CreateVoucherDialog();

  @override
  ConsumerState<_CreateVoucherDialog> createState() => _CreateVoucherDialogState();
}

class _CreateVoucherDialogState extends ConsumerState<_CreateVoucherDialog> {
  final _code = TextEditingController();
  final _program = TextEditingController();
  final _value = TextEditingController(text: '100');
  final _maxUses = TextEditingController();
  String _kind = 'full';
  bool _saving = false;
  String? _error;

  @override
  void dispose() {
    _code.dispose();
    _program.dispose();
    _value.dispose();
    _maxUses.dispose();
    super.dispose();
  }

  Future<void> _save() async {
    setState(() {
      _saving = true;
      _error = null;
    });
    try {
      await ref.read(apiClientProvider).post<Map<String, dynamic>>(
        '/admin/vouchers',
        body: {
          'code': _code.text.trim(),
          'programName': _program.text.trim(),
          'discountKind': _kind,
          'value': _kind == 'full' ? 0 : (int.tryParse(_value.text.trim()) ?? 0),
          'maxUses': ?int.tryParse(_maxUses.text.trim()),
        },
      );
      if (mounted) Navigator.pop(context, true);
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return AlertDialog(
      title: const Text('Create program voucher'),
      content: SizedBox(
        width: 440,
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            TextField(
              key: const Key('voucher-dialog-code'),
              controller: _code,
              decoration: const InputDecoration(labelText: 'Voucher code', hintText: 'MATERNAL100'),
            ),
            const SizedBox(height: 10),
            TextField(
              key: const Key('voucher-dialog-program'),
              controller: _program,
              decoration: const InputDecoration(labelText: 'Program / sponsor name', hintText: 'Abuja Maternal Health Fund'),
            ),
            const SizedBox(height: 10),
            SegmentedButton<String>(
              segments: const [
                ButtonSegment(value: 'full', label: Text('Full (100%)')),
                ButtonSegment(value: 'percent', label: Text('Percent')),
                ButtonSegment(value: 'fixed', label: Text('Fixed (kobo)')),
              ],
              selected: {_kind},
              onSelectionChanged: (s) => setState(() => _kind = s.first),
            ),
            if (_kind != 'full') ...[
              const SizedBox(height: 10),
              TextField(
                controller: _value,
                keyboardType: TextInputType.number,
                decoration: InputDecoration(labelText: _kind == 'percent' ? 'Percent (1-100)' : 'Subsidy in kobo'),
              ),
            ],
            const SizedBox(height: 10),
            TextField(
              controller: _maxUses,
              keyboardType: TextInputType.number,
              decoration: const InputDecoration(labelText: 'Maximum uses (optional)'),
            ),
            if (_error != null) ...[
              const SizedBox(height: 10),
              Text(_error!, style: TextStyle(color: c.danger)),
            ],
          ],
        ),
      ),
      actions: [
        TextButton(onPressed: _saving ? null : () => Navigator.pop(context, false), child: const Text('Cancel')),
        FilledButton(
          key: const Key('voucher-dialog-save'),
          style: compactButton,
          onPressed: _saving ? null : _save,
          child: Text(_saving ? 'Saving…' : 'Create'),
        ),
      ],
    );
  }
}
