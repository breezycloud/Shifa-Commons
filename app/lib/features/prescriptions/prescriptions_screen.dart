import '../../core/widgets/kora_bar.dart';
import 'package:dio/dio.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:image_picker/image_picker.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/format.dart';
import '../../core/public_config.dart';
import '../../core/theme/tokens.dart';
import '../../core/widgets/kora_icons.dart';
import '../../core/widgets/widgets.dart';
import '../catalogue/catalogue_providers.dart';
import '../profile/who_for.dart';
import 'prescription_providers.dart';

/// Upload a prescription for a pharmacist to verify. The app never reads or interprets it:
/// a licensed pharmacist confirms the items (the prototype's "AI recommendation" was removed on purpose).
class PrescriptionsScreen extends ConsumerStatefulWidget {
  const PrescriptionsScreen({super.key});

  @override
  ConsumerState<PrescriptionsScreen> createState() => _PrescriptionsScreenState();
}

class _PrescriptionsScreenState extends ConsumerState<PrescriptionsScreen> {
  bool _uploading = false;
  String? _forId;

  Future<void> _upload(ImageSource source) async {
    final pharmacies = await ref.read(nearbyPharmaciesProvider.future);
    if (!mounted) return;
    if (pharmacies.isEmpty) return showMessage(context, 'No pharmacy near you can review prescriptions yet.');
    final pharmacy = await showModalBottomSheet<String>(
      useRootNavigator: true,
      context: context,
      backgroundColor: context.colors.canvas,
      builder: (ctx) => SafeArea(
        child: ListView(
          shrinkWrap: true,
          padding: const EdgeInsets.all(16),
          children: [
            Text('Which pharmacy should review it?', style: ctx.text.titleMedium),
            const SizedBox(height: 8),
            for (final p in pharmacies)
              ListTile(
                leading: const Icon(Icons.local_pharmacy_outlined),
                title: Text(p.name),
                subtitle: Text('${p.distanceKm} km${p.isOpen24h ? ' · Open 24h' : ''}'),
                onTap: () => Navigator.pop(ctx, p.id),
              ),
          ],
        ),
      ),
    );
    if (pharmacy == null) return;

    final lowData = ref.read(lowDataModeProvider);
    final image = await ImagePicker().pickImage(
      source: source,
      maxWidth: lowData ? 1280 : 2400,
      imageQuality: lowData ? 65 : 85,
    );
    if (image == null) return;
    setState(() => _uploading = true);
    try {
      final bytes = await image.readAsBytes();
      await ref
          .read(apiClientProvider)
          .upload<Map<String, dynamic>>(
            '/prescriptions',
            FormData.fromMap({
              'file': MultipartFile.fromBytes(bytes, filename: image.name.isEmpty ? 'prescription.jpg' : image.name),
              'pharmacyId': pharmacy,
              if (_forId != null) 'dependantId': _forId,
            }),
          );
      ref.invalidate(prescriptionsProvider);
      if (mounted) showMessage(context, 'Sent. A pharmacist will review it and notify you.');
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message);
    } finally {
      if (mounted) setState(() => _uploading = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    final list = ref.watch(prescriptionsProvider);
    return Scaffold(
      appBar: const KoraAppBar(title: 'Prescriptions'),
      body: RefreshIndicator(
        onRefresh: () => ref.refresh(prescriptionsProvider.future),
        child: ListView(
          padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
          children: [
            const _PaperIllustration(),
            const SizedBox(height: 14),
            WhoIsItFor(value: _forId, onChanged: (v) => setState(() => _forId = v), hint: 'The pharmacist sees who the prescription is for.'),
            SurfaceCard(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  const Text('Upload a prescription', style: TextStyle(fontSize: 18, fontWeight: FontWeight.w600)),
                  const SizedBox(height: 4),
                  Text(
                    'Take a clear photo of the whole page, on a flat surface in good light. A licensed pharmacist checks it before anything is dispensed.',
                    style: TextStyle(color: c.muted),
                  ),
                  const SizedBox(height: 16),
                  PillCta(label: _uploading ? 'Uploading…' : 'Take photo', svg: KoraIcons.cam, onPressed: _uploading ? null : () => _upload(ImageSource.camera)),
                  const SizedBox(height: 10),
                  SizedBox(
                    height: 48,
                    child: OutlinedButton.icon(
                      onPressed: _uploading ? null : () => _upload(ImageSource.gallery),
                      icon: KoraIcon(KoraIcons.gallery, size: 20, color: c.ink),
                      label: const Text('From gallery'),
                    ),
                  ),
                ],
              ),
            ),
            const SizedBox(height: 20),
            const SectionHeader('Your prescriptions'),
            list.when(
              loading: () => const LoadingView(),
              error: (e, _) => MessageView(icon: Icons.wifi_off_rounded, title: ApiException.from(e).message),
              data: (items) => items.isEmpty
                  ? const MessageView(
                      icon: Icons.receipt_long_outlined,
                      title: 'None yet',
                      body: 'Uploaded and doctor-issued prescriptions appear here.',
                    )
                  : Column(
                      children: [
                        for (final p in items)
                          Padding(
                            padding: const EdgeInsets.only(bottom: 10),
                            child: SurfaceCard(
                              child: Row(
                                crossAxisAlignment: CrossAxisAlignment.start,
                                children: [
                                  KoraIcon(p.source == 'e_prescription' ? KoraIcons.shield : KoraIcons.doc, size: 22, color: c.ink),
                                  const SizedBox(width: 12),
                                  Expanded(
                                    child: Column(
                                      crossAxisAlignment: CrossAxisAlignment.start,
                                      children: [
                                        Text(
                                          p.prescriberName ?? (p.source == 'e_prescription' ? 'Doctor prescription' : 'Uploaded prescription'),
                                          style: const TextStyle(fontWeight: FontWeight.w600),
                                        ),
                                        Text(
                                          '${p.forLabel != null ? 'For ${p.forLabel} · ' : ''}Sent ${watDate(p.createdAt)}${p.validUntil != null ? ' · valid until ${watDate(p.validUntil!)}' : ''}',
                                          style: TextStyle(color: c.muted, fontSize: 13),
                                        ),
                                        if (p.reviewReason != null) Text(p.reviewReason!, style: TextStyle(color: c.danger, fontSize: 13)),
                                      ],
                                    ),
                                  ),
                                  StatusPill(humanStatus(p.status), tone: StatusPill.toneFor(p.status)),
                                ],
                              ),
                            ),
                          ),
                      ],
                    ),
            ),
          ],
        ),
      ),
    );
  }
}

/// A ruled prescription sheet inside viewfinder corners: the prototype's scan screen, without pretending to read the page.
class _PaperIllustration extends StatelessWidget {
  const _PaperIllustration();

  @override
  Widget build(BuildContext context) {
    final c = context.colors;
    return Container(
      height: 230,
      decoration: BoxDecoration(color: c.ink, borderRadius: BorderRadius.circular(32)),
      child: Center(
        child: SizedBox(
          width: 170,
          height: 190,
          child: Stack(
            children: [
              Positioned.fill(
                child: Container(
                  margin: const EdgeInsets.all(10),
                  padding: const EdgeInsets.all(16),
                  decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(8)),
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      const Text('℞', style: TextStyle(fontSize: 26, fontWeight: FontWeight.w700, color: Color(0xFF16181D))),
                      const SizedBox(height: 8),
                      for (final w in const [1.0, 0.8, 0.9, 0.55, 0.7])
                        Padding(
                          padding: const EdgeInsets.only(bottom: 9),
                          child: FractionallySizedBox(
                            widthFactor: w,
                            child: Container(height: 5, decoration: BoxDecoration(color: const Color(0xFFE6E7EC), borderRadius: BorderRadius.circular(3))),
                          ),
                        ),
                    ],
                  ),
                ),
              ),
              for (final a in const [Alignment.topLeft, Alignment.topRight, Alignment.bottomLeft, Alignment.bottomRight])
                Align(
                  alignment: a,
                  child: Container(
                    width: 26,
                    height: 26,
                    decoration: BoxDecoration(
                      border: Border(
                        top: a.y < 0 ? BorderSide(color: c.primary, width: 3) : BorderSide.none,
                        bottom: a.y > 0 ? BorderSide(color: c.primary, width: 3) : BorderSide.none,
                        left: a.x < 0 ? BorderSide(color: c.primary, width: 3) : BorderSide.none,
                        right: a.x > 0 ? BorderSide(color: c.primary, width: 3) : BorderSide.none,
                      ),
                    ),
                  ),
                ),
            ],
          ),
        ),
      ),
    );
  }
}
