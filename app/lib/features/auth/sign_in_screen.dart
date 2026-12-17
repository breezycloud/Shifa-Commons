import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_error.dart';
import '../../core/auth/auth_controller.dart';
import '../../core/config.dart';
import '../../core/public_config.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/shifa_mark.dart';

class SignInScreen extends ConsumerStatefulWidget {
  const SignInScreen({
    super.key,
    this.headline = const ('Find your', 'medicines fast'),
    this.footer = '${AppConfig.brandName} connects you with licensed pharmacies, doctors and labs. It does not replace medical advice.',
  });

  /// Two-line title (light, bold) before the code step; the partner app passes its own.
  final (String, String) headline;
  final String footer;

  @override
  ConsumerState<SignInScreen> createState() => _SignInScreenState();
}

class _SignInScreenState extends ConsumerState<SignInScreen> {
  final _phone = TextEditingController();
  final _code = TextEditingController();
  OtpChallenge? _challenge;
  bool _busy = false;
  String? _error;
  int _resendIn = 0;
  Timer? _timer;

  @override
  void dispose() {
    _timer?.cancel();
    _phone.dispose();
    _code.dispose();
    super.dispose();
  }

  Future<void> _sendCode() async {
    final allowIntl = ref.read(activePublicConfigProvider).allowInternationalPhones;
    final trimmed = _phone.text.replaceAll(RegExp(r'[\s\-()]'), '');
    final phone = allowIntl && RegExp(r'^\+[1-9]\d{7,14}$').hasMatch(trimmed)
        ? trimmed
        : normaliseNigerianPhone(_phone.text);
    if (phone == null) {
      setState(() => _error = allowIntl
          ? 'Enter a valid international phone number (e.g. +2348031234567).'
          : 'Enter a Nigerian mobile number, e.g. 0803 123 4567.');
      return;
    }
    await _run(() async {
      final challenge = await ref.read(authProvider.notifier).requestCode(phone);
      setState(() {
        _challenge = challenge;
        _code.clear();
      });
      _startCountdown(challenge.resendAfter.inSeconds);
    });
  }

  Future<void> _verify() async {
    if (_code.text.length != 6) {
      setState(() => _error = 'Enter the 6-digit code from the SMS.');
      return;
    }
    await _run(() => ref.read(authProvider.notifier).verify(_challenge!, _code.text));
  }

  Future<void> _run(Future<void> Function() action) async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await action();
    } on ApiException catch (e) {
      setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  void _startCountdown(int seconds) {
    _timer?.cancel();
    setState(() => _resendIn = seconds);
    _timer = Timer.periodic(const Duration(seconds: 1), (t) {
      if (!mounted) return t.cancel();
      setState(() => _resendIn = (_resendIn - 1).clamp(0, 999));
      if (_resendIn == 0) t.cancel();
    });
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final cfg = ref.watch(activePublicConfigProvider);
    final demoMode = AppConfig.demoMode || cfg.demoMode;
    final codeStep = _challenge != null;
    return Scaffold(
      body: SafeArea(
        child: Center(
          child: SingleChildScrollView(
            padding: const EdgeInsets.all(24),
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 420),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  Row(
                    children: [
                      const ShifaMark(size: 44),
                      const SizedBox(width: 12),
                      Expanded(child: Text(AppConfig.brandName, style: context.text.headlineMedium)),
                    ],
                  ),
                  const SizedBox(height: 40),
                  Text(
                    codeStep ? 'Enter your code' : widget.headline.$1,
                    style: context.text.displaySmall?.copyWith(fontWeight: FontWeight.w300, color: c.muted),
                  ),
                  Text(codeStep ? 'from the SMS' : widget.headline.$2, style: context.text.displaySmall),
                  const SizedBox(height: 12),
                  Text(
                    codeStep ? 'We sent a 6-digit code to ${_challenge!.phone}.' : 'Sign in with your phone number. We will text you a code.',
                    style: TextStyle(color: c.muted),
                  ),
                  const SizedBox(height: 28),
                  if (!codeStep)
                    TextField(
                      key: const Key('phone'),
                      controller: _phone,
                      autofocus: true,
                      keyboardType: TextInputType.phone,
                      autofillHints: const [AutofillHints.telephoneNumber],
                      decoration: const InputDecoration(hintText: '0803 123 4567', prefixIcon: Icon(Icons.phone_iphone_rounded)),
                      onSubmitted: (_) => _sendCode(),
                    )
                  else
                    TextField(
                      key: const Key('code'),
                      controller: _code,
                      autofocus: true,
                      keyboardType: TextInputType.number,
                      autofillHints: const [AutofillHints.oneTimeCode],
                      maxLength: 6,
                      inputFormatters: [FilteringTextInputFormatter.digitsOnly],
                      style: const TextStyle(fontSize: 24, letterSpacing: 8, fontWeight: FontWeight.w700),
                      textAlign: TextAlign.center,
                      decoration: const InputDecoration(hintText: '••••••', counterText: ''),
                      onSubmitted: (_) => _verify(),
                    ),
                  if (_error != null) ...[const SizedBox(height: 12), Text(_error!, style: TextStyle(color: c.danger))],
                  const SizedBox(height: 20),
                  FilledButton(
                    onPressed: _busy ? null : (codeStep ? _verify : _sendCode),
                    child: _busy
                        ? SizedBox.square(dimension: 22, child: CircularProgressIndicator(strokeWidth: 2.5, color: c.onInk))
                        : Text(codeStep ? 'Sign in' : 'Send code'),
                  ),
                  if (codeStep) ...[
                    const SizedBox(height: 8),
                    Wrap(
                      alignment: WrapAlignment.spaceBetween,
                      children: [
                        TextButton(onPressed: _busy ? null : () => setState(() => _challenge = null), child: const Text('Change number')),
                        TextButton(
                          onPressed: _busy || _resendIn > 0 ? null : _sendCode,
                          child: Text(_resendIn > 0 ? 'Resend in ${_resendIn}s' : 'Resend code'),
                        ),
                      ],
                    ),
                  ],
                  if (!codeStep && demoMode) ...[
                    const SizedBox(height: 10),
                    Align(
                      alignment: Alignment.centerLeft,
                      child: ActionChip(
                        key: const Key('demo-autofill'),
                        avatar: const Icon(Icons.bolt_rounded, size: 16),
                        label: const Text('Use local demo number'),
                        onPressed: _busy
                            ? null
                            : () {
                                _phone.text = '0803 118 0001';
                                setState(() => _error = null);
                              },
                      ),
                    ),
                  ],
                  const SizedBox(height: 24),
                  Text(
                    widget.footer,
                    style: TextStyle(color: c.muted, fontSize: 12),
                    textAlign: TextAlign.center,
                  ),
                ],
              ),
            ),
          ),
        ),
      ),
    );
  }
}
