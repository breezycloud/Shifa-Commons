import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../api/api_client.dart';
import '../api/api_error.dart';
import '../format.dart';
import '../onboarding/onboarding_widgets.dart';
import '../theme/tokens.dart';
import '../widgets/actions.dart';
import '../widgets/kora_bar.dart';
import '../widgets/kora_icons.dart';
import '../widgets/widgets.dart';
import 'payout_models.dart';

/// Where someone adds the bank account their money is paid into (a rider's earnings, a pharmacy's, lab's or doctor's takings). The bank is
/// asked whose account it is, the person confirms the name, and only then is it saved. The number is never shown again: only the bank and
/// the last four digits. [paths] says which endpoints this is for; [onChanged] runs after a save or removal so callers can refresh.
class PayoutScreen extends ConsumerStatefulWidget {
  const PayoutScreen({super.key, required this.paths, this.heading = 'Where should we pay you?', this.intro, this.heldNote, this.onChanged});
  final PayoutPaths paths;
  final String heading;
  final String? intro;

  /// Shown on a saved account whose name differs and is waiting for operations.
  final String? heldNote;
  final VoidCallback? onChanged;

  @override
  ConsumerState<PayoutScreen> createState() => _PayoutScreenState();
}

class _PayoutScreenState extends ConsumerState<PayoutScreen> {
  final _number = TextEditingController();
  BankInfo? _bank;
  BankCheck? _checked;
  bool _changing = false, _busy = false;
  String? _error;

  @override
  void dispose() {
    _number.dispose();
    super.dispose();
  }

  bool get _ready => _bank != null && _number.text.length == 10;

  Future<void> _pickBank(List<BankInfo> banks) async {
    final picked = await showModalBottomSheet<BankInfo>(
      context: context,
      isScrollControlled: true,
      useRootNavigator: true,
      builder: (_) => _BankPicker(banks: banks),
    );
    if (picked != null) {
      setState(() {
        _bank = picked;
        _checked = null;
        _error = null;
      });
    }
  }

  Future<void> _check() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final r = await ref.read(apiClientProvider).post<Map<String, dynamic>>(widget.paths.check, body: {'bankCode': _bank!.code, 'accountNumber': _number.text});
      setState(() => _checked = BankCheck(r['accountName'] as String, r['nameMatches'] as bool));
    } on ApiException catch (e) {
      setState(() {
        _checked = null;
        _error = e.fieldErrors.values.expand((v) => v).firstOrNull ?? e.message;
      });
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _save() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await ref.read(apiClientProvider).put<Object?>(widget.paths.account, body: {'bankCode': _bank!.code, 'accountNumber': _number.text, 'accountName': _checked!.accountName});
      ref.invalidate(payoutAccountProvider(widget.paths.account));
      widget.onChanged?.call();
      if (!mounted) return;
      showMessage(context, 'Saved. Your earnings are paid to this account.');
      setState(() {
        _changing = false;
        _checked = null;
        _bank = null;
        _number.clear();
      });
    } on ApiException catch (e) {
      setState(() {
        _error = e.message;
        if (e.code == 'name_changed') _checked = null;
      });
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _remove() async {
    if (!await confirm(context, title: 'Remove this account?', body: 'You will not be paid until you add one again.', yes: 'Remove')) return;
    try {
      await ref.read(apiClientProvider).delete<void>(widget.paths.account);
      ref.invalidate(payoutAccountProvider(widget.paths.account));
      widget.onChanged?.call();
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final saved = ref.watch(payoutAccountProvider(widget.paths.account));
    final banks = ref.watch(payoutBanksProvider(widget.paths.banks));
    return OnboardPage(
      title: 'Payout account',
      children: [
        saved.when(
          loading: () => const Padding(padding: EdgeInsets.all(32), child: LoadingView()),
          error: (e, _) => MessageView(icon: Icons.wifi_off_rounded, title: ApiException.from(e).message, actionLabel: 'Try again', onAction: () => ref.invalidate(payoutAccountProvider(widget.paths.account))),
          data: (bank) {
            final again = bank != null && !bank.usable;   // saved for a provider that is no longer on
            if (bank != null && bank.usable && !_changing) {
              return Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  Container(
                    padding: const EdgeInsets.all(20),
                    decoration: BoxDecoration(color: c.ink, borderRadius: BorderRadius.circular(28)),
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text('PAID TO', style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600, letterSpacing: 0.9, color: c.onInk.withValues(alpha: 0.7))),
                        const SizedBox(height: 8),
                        Text(bank.bankName, style: TextStyle(fontSize: 22, fontWeight: FontWeight.w600, color: c.onInk)),
                        const SizedBox(height: 2),
                        Text('•••• •••• ${bank.last4}', style: TextStyle(fontSize: 20, letterSpacing: 2, color: c.onInk)),
                        const SizedBox(height: 10),
                        Text(bank.accountName, style: TextStyle(color: c.onInk.withValues(alpha: 0.85), fontWeight: FontWeight.w600)),
                        Text('Checked with the bank on ${watDate(bank.verifiedAt)}', style: TextStyle(color: c.onInk.withValues(alpha: 0.65), fontSize: 12.5)),
                      ],
                    ),
                  ),
                  if (!bank.settling) ...[
                    const SizedBox(height: 12),
                    Container(
                      padding: const EdgeInsets.all(16),
                      decoration: BoxDecoration(color: c.warning.withValues(alpha: 0.16), borderRadius: BorderRadius.circular(24)),
                      child: Text(widget.heldNote ?? 'The name on this account does not look like the name on your profile. Operations will check it before your first payout. A relative\'s account is fine if you tell them.', style: TextStyle(height: 1.4, color: c.ink)),
                    ),
                  ],
                  const SizedBox(height: 16),
                  OutlinedButton(key: const Key('bank-change'), onPressed: () => setState(() => _changing = true), child: const Text('Use a different account')),
                  const SizedBox(height: 8),
                  TextButton(onPressed: _remove, child: Text('Remove this account', style: TextStyle(color: c.danger))),
                ],
              );
            }
            return Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                OnboardCard(
                  title: bank == null || again ? widget.heading : 'New account',
                  subtitle: widget.intro ?? 'Use an account in your own name. We ask the bank who owns it, so you can check it is yours before saving.',
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.stretch,
                    children: [
                      banks.when(
                        loading: () => const LinearProgressIndicator(),
                        error: (e, _) => Text(ApiException.from(e).message, style: TextStyle(color: c.danger)),
                        data: (list) => Material(
                          color: c.canvas,
                          borderRadius: BorderRadius.circular(20),
                          child: InkWell(
                            key: const Key('bank-pick'),
                            borderRadius: BorderRadius.circular(20),
                            onTap: () => _pickBank(list),
                            child: Padding(
                              padding: const EdgeInsets.symmetric(horizontal: 18, vertical: 16),
                              child: Row(
                                children: [
                                  KoraIcon(KoraIcons.bank, size: 20, color: c.ink),
                                  const SizedBox(width: 12),
                                  Expanded(child: Text(_bank?.name ?? 'Choose your bank', style: TextStyle(color: _bank == null ? c.muted : c.ink, fontSize: 15.5))),
                                  KoraIcon(KoraIcons.chevron, size: 18, color: c.muted),
                                ],
                              ),
                            ),
                          ),
                        ),
                      ),
                      const SizedBox(height: 12),
                      TextField(
                        key: const Key('bank-number'),
                        controller: _number,
                        keyboardType: TextInputType.number,
                        inputFormatters: [FilteringTextInputFormatter.digitsOnly, LengthLimitingTextInputFormatter(10)],
                        decoration: const InputDecoration(labelText: 'Account number (10 digits)'),
                        onChanged: (_) => setState(() {
                          _checked = null;
                          _error = null;
                        }),
                      ),
                    ],
                  ),
                ),
                if (again) ...[
                  Container(
                    key: const Key('bank-again'),
                    margin: const EdgeInsets.only(top: 12),
                    padding: const EdgeInsets.all(16),
                    decoration: BoxDecoration(color: c.warning.withValues(alpha: 0.16), borderRadius: BorderRadius.circular(24)),
                    child: Text('Your saved account ending ${bank.last4} was set up with our previous payment provider. Add it again so we can pay you.', style: TextStyle(height: 1.4, color: c.ink)),
                  ),
                ],
                if (_error != null) ...[
                  const SizedBox(height: 12),
                  Text(_error!, key: const Key('bank-error'), style: TextStyle(color: c.danger, fontWeight: FontWeight.w600)),
                ],
                if (_checked != null) ...[
                  const SizedBox(height: 12),
                  Container(
                    padding: const EdgeInsets.all(18),
                    decoration: BoxDecoration(color: c.primarySoft, borderRadius: BorderRadius.circular(28)),
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        const Text('The bank says this account belongs to', style: TextStyle(height: 1.3)),
                        const SizedBox(height: 4),
                        Text(_checked!.accountName, key: const Key('bank-account-name'), style: const TextStyle(fontSize: 20, fontWeight: FontWeight.w700)),
                        if (!_checked!.nameMatches) ...[
                          const SizedBox(height: 8),
                          Text('This does not look like the name on your profile. You can still save it; operations will check before paying.', style: TextStyle(color: c.ink.withValues(alpha: 0.8), fontSize: 13, height: 1.4)),
                        ],
                      ],
                    ),
                  ),
                ],
                const SizedBox(height: 16),
                if (_checked == null)
                  PillCta(key: const Key('bank-check'), label: 'Check account', loading: _busy, onPressed: _ready && !_busy ? _check : null)
                else ...[
                  PillCta(key: const Key('bank-save'), label: 'Yes, save it', loading: _busy, onPressed: _busy ? null : _save),
                  const SizedBox(height: 8),
                  TextButton(onPressed: () => setState(() => _checked = null), child: const Text('No, change the details')),
                ],
                if (bank != null) TextButton(onPressed: () => setState(() => _changing = false), child: const Text('Cancel')),
              ],
            );
          },
        ),
      ],
    );
  }
}

class _BankPicker extends StatefulWidget {
  const _BankPicker({required this.banks});
  final List<BankInfo> banks;

  @override
  State<_BankPicker> createState() => _BankPickerState();
}

class _BankPickerState extends State<_BankPicker> {
  String _q = '';

  @override
  Widget build(BuildContext context) {
    final shown = widget.banks.where((b) => b.name.toLowerCase().contains(_q.toLowerCase())).toList();
    return SafeArea(
      child: Padding(
        padding: EdgeInsets.only(bottom: MediaQuery.viewInsetsOf(context).bottom),
        child: SizedBox(
          height: MediaQuery.sizeOf(context).height * 0.7,
          child: Column(
            children: [
              Padding(
                padding: const EdgeInsets.fromLTRB(16, 0, 16, 8),
                child: TextField(key: const Key('bank-search'), autofocus: false, decoration: const InputDecoration(hintText: 'Search banks'), onChanged: (v) => setState(() => _q = v)),
              ),
              Expanded(
                child: ListView(
                  children: [
                    for (final b in shown) ListTile(key: Key('bank-${b.code}'), title: Text(b.name), onTap: () => Navigator.pop(context, b)),
                    if (shown.isEmpty) const Padding(padding: EdgeInsets.all(24), child: Text('No bank matches.')),
                  ],
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}
