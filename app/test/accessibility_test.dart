import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/main_admin.dart';
import 'package:healthmarket/main_doctor.dart';
import 'package:healthmarket/main_lab.dart';
import 'package:healthmarket/main_partner.dart';

import 'support/harness.dart';

// Accessibility checks on the main screens of every app, with Flutter's own guidelines:
// - tap targets at least 48x48 (Android) and 44x44 (iOS),
// - every tappable thing has a label a screen reader can read out,
// - text contrast at least 4.5:1 (3:1 for large text),
// - and nothing overflows when the phone's text size is set to 200%.

const _phone = Size(390, 844);
const _signedIn = Tokens('a', 'r');

Future<void> _meetsGuidelines(WidgetTester tester) async {
  await expectLater(tester, meetsGuideline(androidTapTargetGuideline));
  await expectLater(tester, meetsGuideline(iOSTapTargetGuideline));
  await expectLater(tester, meetsGuideline(labeledTapTargetGuideline));
  await expectLater(tester, meetsGuideline(textContrastGuideline));
}

Future<void> _survivesLargeText(WidgetTester tester) async {
  tester.platformDispatcher.textScaleFactorTestValue = 2.0;
  addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
  await tester.pumpAndSettle();
  expect(tester.takeException(), isNull, reason: 'overflow or layout error at 200% text');
}

/// Runs the guideline checks, then the large-text check, on whatever [open] puts on screen.
Future<void> _check(WidgetTester tester, Future<void> Function() open) async {
  final semantics = tester.ensureSemantics();
  await open();
  await _meetsGuidelines(tester);
  await _survivesLargeText(tester);
  semantics.dispose();
}

final _doctor = {
  'id': 'd1',
  'fullName': 'Dr. Dev One',
  'specialty': 'General Practice',
  'status': 'active',
  'feeKobo': 800000,
  'mdcnVerified': true,
  'roles': ['doctor'],
};

Map<String, Object?> _consult() => {
  'id': 'c1',
  'patientId': 'p1',
  'patientName': 'Amina Bello',
  'startsAt': DateTime.now().toUtc().add(const Duration(hours: 1)).toIso8601String(),
  'endsAt': DateTime.now().toUtc().add(const Duration(hours: 1, minutes: 30)).toIso8601String(),
  'mode': 'chat',
  'status': 'confirmed',
  'reason': 'Recurring headaches for two weeks',
  'notes': null,
  'forLabel': 'Chidi Okonkwo, child, 8 yrs',
};

void main() {
  group('patient app', () {
    testWidgets('sign-in', (tester) => _check(tester, () => pumpApp(tester, size: _phone)));

    testWidgets('home', (tester) => _check(tester, () => pumpApp(tester, size: _phone, tokens: _signedIn)));

    testWidgets('profile', (tester) async {
      await _check(tester, () async {
        await pumpApp(tester, size: _phone, tokens: _signedIn);
        await goTo(tester, '/profile');
      });
    });

    testWidgets('privacy and data', (tester) async {
      await _check(tester, () async {
        await pumpApp(tester, size: _phone, tokens: _signedIn, extra: {'GET /me/consents': (200, <Object>[])});
        await goTo(tester, '/profile/privacy');
      });
    });

    testWidgets('health profile', (tester) async {
      await _check(tester, () async {
        await pumpApp(
          tester,
          size: _phone,
          tokens: _signedIn,
          extra: {
            'GET /me/health-profile': (
              200,
              {'allergies': 'Penicillin', 'conditions': null, 'medications': null, 'bloodGroup': 'O+', 'genotype': 'AA', 'updatedAt': null},
            ),
          },
        );
        await goTo(tester, '/profile/health');
      });
    });
  });

  testWidgets('pharmacy app: order board', (tester) async {
    await _check(
      tester,
      () => pumpApp(
        tester,
        size: _phone,
        tokens: _signedIn,
        app: const PartnerApp(),
        extra: {
          'GET /partner/pharmacies/mine': (
            200,
            [
              {
                'id': 'p1',
                'name': 'Wuse Care Pharmacy',
                'area': 'Wuse II',
                'status': 'active',
                'isOpen24h': true,
                'isApplicant': true,
                'roles': ['pharmacy_owner'],
              },
            ],
          ),
          'GET /partner/pharmacies/p1/orders': (
            200,
            [
              {
                'id': '01a19d00-0000-7000-8000-00000000a1b2',
                'status': 'placed',
                'fulfilment': 'pickup',
                'subtotalKobo': 300000,
                'prescriptionId': null,
                'createdAt': DateTime.now().toUtc().toIso8601String(),
                'items': [
                  {'productId': 'x1', 'productName': 'Paracetamol 500mg', 'qty': 2, 'unitPriceKobo': 150000, 'rxRequired': false},
                ],
                'forLabel': 'Chidi Okonkwo, child, 8 yrs',
              },
            ],
          ),
        },
      ),
    );
  });

  testWidgets('doctor app: consults', (tester) async {
    await _check(
      tester,
      () => pumpApp(
        tester,
        size: _phone,
        tokens: _signedIn,
        app: const DoctorApp(),
        extra: {
          'GET /partner/doctors/mine': (200, [_doctor]),
          'GET /partner/doctors/d1/consults': (200, [_consult()]),
        },
      ),
    );
  });

  testWidgets('lab app: bookings', (tester) async {
    await _check(
      tester,
      () => pumpApp(
        tester,
        size: _phone,
        tokens: _signedIn,
        app: const LabApp(),
        extra: {
          'GET /partner/labs/mine': (
            200,
            [
              {
                'id': 'l1',
                'name': 'Sample Diagnostics Wuse',
                'status': 'active',
                'homeCollection': true,
                'isOwner': true,
                'roles': ['lab_staff'],
              },
            ],
          ),
          'GET /partner/labs/l1/staff': (200, <Object>[]),
          'GET /partner/labs/l1/bookings': (200, <Object>[]),
        },
      ),
    );
  });

  testWidgets('operations console: overview', (tester) async {
    await _check(
      tester,
      () => pumpApp(
        tester,
        size: _phone,
        tokens: _signedIn,
        app: const AdminApp(),
        extra: {
          'GET /me': (
            200,
            {
              'id': 'a1',
              'phone': '+2348000000001',
              'email': null,
              'fullName': 'Dev Admin',
              'dateOfBirth': null,
              'sex': null,
              'roles': ['admin'],
            },
          ),
          'GET /admin/metrics/today': (
            200,
            {
              'ordersCreated': 12,
              'ordersPaid': 10,
              'gmvKobo': 4520000,
              'commissionKobo': 452000,
              'pendingPharmacies': 1,
              'rxAwaitingReview': 3,
              'openDeliveries': 2,
              'outboxBacklog': 0,
              'failedWebhooks': 0,
              'pendingDoctors': 0,
              'pendingLabs': 0,
              'openDisputes': 1,
              'failedRefunds': 1,
              'reconciliationIssues': 0,
              'failedEvents': 0,
              'awaitingReturn': 1,
            },
          ),
        },
      ),
    );
  });

  // ---- a wider sweep: the denser screens of each app

  const statement = {
    'creditsKobo': 1200000,
    'debitsKobo': 600000,
    'netKobo': 600000,
    'lines': [
      {'at': '2026-11-03T10:00:00Z', 'direction': 'C', 'amountKobo': 600000, 'memo': ''},
      {'at': '2026-11-03T12:00:00Z', 'direction': 'D', 'amountKobo': 600000, 'memo': ''},
    ],
  };

  group('more screens', () {
    testWidgets('patient: doctors list', (tester) async {
      await _check(tester, () async {
        await pumpApp(
          tester,
          size: _phone,
          tokens: _signedIn,
          extra: {
            'GET /doctors': (
              200,
              [
                {
                  'id': 'd1',
                  'fullName': 'Dr. Ada Okafor',
                  'specialty': 'General Practice',
                  'mdcnFolio': 'MDCN/12345',
                  'verified': true,
                  'facility': 'Wuse District Hospital',
                  'languages': ['en', 'ha'],
                  'feeKobo': 800000,
                  'rating': 4.8,
                  'modes': ['chat', 'in_person'],
                },
              ],
            ),
          },
        );
        await goTo(tester, '/doctors');
      });
    });

    testWidgets('patient: people you care for', (tester) async {
      await _check(tester, () async {
        await pumpApp(
          tester,
          size: _phone,
          tokens: _signedIn,
          extra: {
            'GET /me/dependants': (
              200,
              [
                {'id': 'd1', 'fullName': 'Ngozi Bello', 'relationship': 'Parent', 'dateOfBirth': '1958-02-11', 'sex': 'F'},
              ],
            ),
          },
        );
        await goTo(tester, '/profile/people');
      });
    });

    testWidgets('patient: assistant', (tester) async {
      await _check(tester, () async {
        await pumpApp(tester, size: _phone, tokens: _signedIn);
        await goTo(tester, '/assistant');
      });
    });

    testWidgets('doctor app: earnings', (tester) async {
      await _check(tester, () async {
        await pumpApp(
          tester,
          size: _phone,
          tokens: _signedIn,
          app: const DoctorApp(),
          extra: {
            'GET /partner/doctors/mine': (200, [_doctor]),
            'GET /partner/doctors/d1/consults': (200, <Object>[]),
            'GET /partner/doctor/d1/earnings': (200, statement),
          },
        );
        await tester.tap(find.text('Earnings'));
        await tester.pumpAndSettle();
      });
    });

    testWidgets('lab app: earnings', (tester) async {
      await _check(tester, () async {
        await pumpApp(
          tester,
          size: _phone,
          tokens: _signedIn,
          app: const LabApp(),
          extra: {
            'GET /partner/labs/mine': (
              200,
              [
                {
                  'id': 'l1',
                  'name': 'Sample Diagnostics Wuse',
                  'status': 'active',
                  'homeCollection': true,
                  'isOwner': true,
                  'roles': ['lab_staff'],
                },
              ],
            ),
            'GET /partner/labs/l1/staff': (200, <Object>[]),
            'GET /partner/labs/l1/bookings': (200, <Object>[]),
            'GET /partner/lab/l1/earnings': (200, statement),
          },
        );
        await tester.tap(find.text('Earnings'));
        await tester.pumpAndSettle();
      });
    });

    testWidgets('lab app: team', (tester) async {
      await _check(tester, () async {
        await pumpApp(
          tester,
          size: _phone,
          tokens: _signedIn,
          app: const LabApp(),
          extra: {
            'GET /partner/labs/mine': (
              200,
              [
                {
                  'id': 'l1',
                  'name': 'Sample Diagnostics Wuse',
                  'status': 'active',
                  'homeCollection': true,
                  'isOwner': true,
                  'roles': ['lab_staff'],
                },
              ],
            ),
            'GET /partner/labs/l1/staff': (
              200,
              [
                {
                  'userId': 'u-owner',
                  'phoneE164': '+2348000000021',
                  'fullName': 'Lab Owner',
                  'role': 'lab_staff',
                  'grantedAt': '2026-11-01T08:00:00Z',
                },
                {
                  'userId': 'u-nurse',
                  'phoneE164': '+2348031110099',
                  'fullName': 'Nurse Ada',
                  'role': 'lab_staff',
                  'grantedAt': '2026-11-02T08:00:00Z',
                },
              ],
            ),
            'GET /partner/labs/l1/bookings': (200, <Object>[]),
          },
        );
        await tester.tap(find.text('Team'));
        await tester.pumpAndSettle();
      });
    });
  });
}
