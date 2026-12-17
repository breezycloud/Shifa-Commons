import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/doctor/doctor_router.dart';
import 'package:healthmarket/main_doctor.dart';

import 'support/harness.dart';

const _desk = Size(1280, 900);
const _phone = Size(390, 844);
const _signedIn = Tokens('a', 'r');

Map<String, Object?> _doctor({String status = 'active', List<String> roles = const ['doctor']}) => {
  'id': 'd1',
  'fullName': 'Dr. Dev One',
  'specialty': 'General Practice',
  'status': status,
  'feeKobo': 800000,
  'mdcnVerified': status == 'active',
  'roles': roles,
};

Map<String, Object?> _consult(String status, {String mode = 'video', String id = 'c1'}) => {
  'id': id,
  'patientId': 'p1',
  'patientName': 'Amina Bello',
  'startsAt': DateTime.now().toUtc().add(const Duration(minutes: 5)).toIso8601String(),
  'endsAt': DateTime.now().toUtc().add(const Duration(minutes: 35)).toIso8601String(),
  'mode': mode,
  'status': status,
  'reason': 'Recurring headaches for two weeks',
  'notes': null,
};

Future<FakeApi> _pump(WidgetTester tester, Map<String, (int, Object?)> routes, {Size size = _desk}) =>
    pumpApp(tester, size: size, tokens: _signedIn, app: const DoctorApp(), extra: routes);

void main() {
  testWidgets('signed out: doctor sign-in has its own wording', (tester) async {
    await pumpApp(tester, size: _desk, app: const DoctorApp());
    expect(find.text('Your consults,'), findsOneWidget);
    expect(find.textContaining('For registered doctors'), findsOneWidget);
  });

  testWidgets('no profile yet: invited to apply', (tester) async {
    await _pump(tester, {'GET /partner/doctors/mine': (200, <Object>[])});
    expect(find.text('Consult with patients across Abuja'), findsOneWidget);
    expect(find.text('Apply as a doctor'), findsOneWidget);
  });

  testWidgets('application under review shows its status and a way to check again', (tester) async {
    await _pump(tester, {
      'GET /partner/doctors/mine': (200, [_doctor(status: 'pending', roles: const [])]),
    });
    expect(find.text('Under review'), findsOneWidget);
    expect(find.text('Check my application again'), findsOneWidget);
  });

  testWidgets('applying sends the folio and the fee in kobo', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/doctors/mine': (200, <Object>[]),
      'POST /partner/doctors': (201, {'id': 'd1', 'status': 'pending'}),
    }, size: const Size(1280, 1300));
    await tester.tap(find.text('Apply as a doctor'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Send application'));
    await tester.pumpAndSettle();
    expect(find.text('Required'), findsWidgets);
    expect(api.calls, isNot(contains('POST /partner/doctors')));

    await tester.enterText(find.widgetWithText(TextFormField, 'Full name'), 'Dr. Ngozi Eze');
    await tester.enterText(find.widgetWithText(TextFormField, 'Specialty'), 'Cardiology');
    await tester.enterText(find.widgetWithText(TextFormField, 'MDCN folio number'), 'MDCN-12345');
    await tester.enterText(find.widgetWithText(TextFormField, 'Fee per consult (₦)'), '15,000');
    await tester.tap(find.text('Send application'));
    await tester.pumpAndSettle();

    final body = api.bodies['POST /partner/doctors']! as Map;
    expect((body['fullName'], body['mdcnFolio'], body['feeKobo']), ('Dr. Ngozi Eze', 'MDCN-12345', 1500000));
    expect(body['languages'], ['English']);
  });

  testWidgets('one approved profile opens straight into today\'s consults', (tester) async {
    await _pump(tester, {
      'GET /partner/doctors/mine': (200, [_doctor()]),
      'GET /partner/doctors/d1/consults': (200, [_consult('confirmed')]),
    });
    expect(find.text('Dr. Dev One'), findsWidgets);
    expect(find.text('Amina Bello'), findsOneWidget);
    expect(find.text('Confirmed'), findsOneWidget);
    expect(find.text('Hours'), findsOneWidget);
  });

  testWidgets('a consult booked for a child names the child, and who booked it', (tester) async {
    await _pump(tester, {
      'GET /partner/doctors/mine': (200, [_doctor()]),
      'GET /partner/doctors/d1/consults': (
        200,
        [
          {..._consult('confirmed'), 'forLabel': 'Chidi Okonkwo, child, 8 yrs'},
        ],
      ),
    });
    expect(find.text('For Chidi Okonkwo, child, 8 yrs'), findsOneWidget);
    await tester.tap(find.text('For Chidi Okonkwo, child, 8 yrs'));
    await tester.pumpAndSettle();
    expect(find.text('Chidi Okonkwo, child, 8 yrs'), findsOneWidget);
    expect(find.text('Booked by'), findsOneWidget);
    expect(find.text('Amina Bello'), findsOneWidget);
  });

  testWidgets('starting a confirmed consult calls the API', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/doctors/mine': (200, [_doctor()]),
      'GET /partner/doctors/d1/consults': (200, [_consult('confirmed')]),
      'POST /partner/consults/c1/start': (204, null),
    });
    await tester.tap(find.text('Amina Bello'));
    await tester.pumpAndSettle();
    expect(find.text('Recurring headaches for two weeks'), findsOneWidget);
    expect(find.text('Prescribe'), findsNothing); // not before the consult is held

    await tester.tap(find.text('Start consult'));
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /partner/consults/c1/start'));
  });

  testWidgets('completing needs notes, and cancelling needs a reason the patient will see', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/doctors/mine': (200, [_doctor()]),
      'GET /partner/doctors/d1/consults': (200, [_consult('in_progress', mode: 'chat')]),
      'POST /partner/consults/c1/complete': (204, null),
    });
    await tester.tap(find.text('Amina Bello'));
    await tester.pumpAndSettle();
    expect(find.text('Join video call'), findsNothing); // a chat consult has no video room
    expect(find.text('Prescribe'), findsOneWidget);

    await tester.tap(find.text('Complete consult'));
    await tester.pumpAndSettle();
    await tester.enterText(find.byType(TextField), 'Tension headache. Advised rest, fluids and paracetamol.');
    await tester.pumpAndSettle();
    await tester.tap(find.widgetWithText(FilledButton, 'Complete'));
    await tester.pumpAndSettle();
    expect((api.bodies['POST /partner/consults/c1/complete']! as Map)['notes'], contains('Tension headache'));
  });

  testWidgets('cancel asks for a reason first', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/doctors/mine': (200, [_doctor()]),
      'GET /partner/doctors/d1/consults': (200, [_consult('confirmed')]),
      'POST /partner/consults/c1/cancel': (204, null),
    });
    await tester.tap(find.text('Amina Bello'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Cancel consult'));
    await tester.pumpAndSettle();
    await tester.enterText(find.byType(TextField), 'Emergency at the hospital');
    await tester.pumpAndSettle();
    await tester.tap(find.widgetWithText(FilledButton, 'Cancel consult'));
    await tester.pumpAndSettle();
    expect((api.bodies['POST /partner/consults/c1/cancel']! as Map)['reason'], 'Emergency at the hospital');
  });

  testWidgets('prescribing validates, then sends the items as written', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/doctors/mine': (200, [_doctor()]),
      'GET /partner/doctors/d1/consults': (200, [_consult('in_progress')]),
      'POST /partner/consults/c1/prescriptions': (201, {'id': 'rx1'}),
    });
    await tester.tap(find.text('Amina Bello'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Prescribe'));
    await tester.pumpAndSettle();

    await tester.tap(find.text('Send prescription'));
    await tester.pumpAndSettle();
    expect(find.text('Required'), findsOneWidget);
    expect(api.calls, isNot(contains('POST /partner/consults/c1/prescriptions')));

    await tester.enterText(find.widgetWithText(TextFormField, 'Name and strength'), 'Amlodipine 5mg tablets');
    await tester.enterText(find.widgetWithText(TextFormField, 'How to take it'), 'One tablet daily');
    await tester.enterText(find.widgetWithText(TextFormField, 'Quantity (optional)'), '28');
    await tester.tap(find.text('Send prescription'));
    await tester.pumpAndSettle();

    final body = api.bodies['POST /partner/consults/c1/prescriptions']! as Map;
    expect((body['items'] as List).single, {
      'productId': null,
      'writtenName': 'Amlodipine 5mg tablets',
      'dosage': 'One tablet daily',
      'quantity': 28,
    });
    expect((body['validDays'], body['refillsAllowed']), (30, 0));
  });

  testWidgets('hours: add a window, overlapping ones block saving, saving replaces the template', (tester) async {
    final api = await _pump(tester, {
      'GET /partner/doctors/mine': (200, [_doctor()]),
      'GET /partner/doctors/d1/consults': (200, <Object>[]),
      'GET /partner/doctors/d1/availability': (
        200,
        [
          {'weekday': 1, 'startTime': '09:00:00', 'endTime': '12:00:00', 'slotMinutes': 30},
        ],
      ),
      'PUT /partner/doctors/d1/availability': (204, null),
    });
    await goTo(tester, '/d/d1/availability', router: doctorRouterProvider);
    expect(find.text('Save hours'), findsOneWidget);
    expect(tester.widget<FilledButton>(find.widgetWithText(FilledButton, 'Save hours')).onPressed, isNull); // nothing changed

    await tester.tap(find.text('Add a window')); // Monday 09:00-12:00 again: overlaps the first
    await tester.pumpAndSettle();
    expect(find.textContaining('two windows overlap'), findsOneWidget);
    expect(tester.widget<FilledButton>(find.widgetWithText(FilledButton, 'Save hours')).onPressed, isNull);

    await tester.tap(find.byTooltip('Remove').last); // drop the duplicate, then add a different day instead
    await tester.pumpAndSettle();
    await tester.tap(find.text('Add a window'));
    await tester.pumpAndSettle();
    await tester.tap(find.byType(DropdownButtonFormField<int>).at(2)); // the new window's day
    await tester.pumpAndSettle();
    await tester.tap(find.text('Wednesday').last);
    await tester.pumpAndSettle();
    await tester.tap(find.text('Save hours'));
    await tester.pumpAndSettle();

    final body = api.bodies['PUT /partner/doctors/d1/availability']! as List;
    expect(body, [
      {'weekday': 1, 'startTime': '09:00:00', 'endTime': '12:00:00', 'slotMinutes': 30},
      {'weekday': 3, 'startTime': '09:00:00', 'endTime': '12:00:00', 'slotMinutes': 30},
    ]);
  });

  testWidgets('earnings: consult fees after commission, less refunds, with each entry', (tester) async {
    await _pump(tester, {
      'GET /partner/doctors/mine': (200, [_doctor()]),
      'GET /partner/doctor/d1/consults': (200, <Object>[]),
      'GET /partner/doctors/d1/consults': (200, <Object>[]),
      'GET /partner/doctor/d1/earnings': (
        200,
        {
          'creditsKobo': 1200000,
          'debitsKobo': 600000,
          'netKobo': 600000,
          'lines': [
            {'at': '2026-11-03T10:00:00Z', 'direction': 'C', 'amountKobo': 600000, 'memo': ''},
            {'at': '2026-11-03T11:00:00Z', 'direction': 'C', 'amountKobo': 600000, 'memo': ''},
            {'at': '2026-11-03T12:00:00Z', 'direction': 'D', 'amountKobo': 600000, 'memo': ''},
          ],
        },
      ),
    });
    await tester.tap(find.text('Earnings'));
    await tester.pumpAndSettle();
    expect(find.text('Consult fees after commission'), findsOneWidget);
    expect(find.textContaining('₦12,000'), findsOneWidget); // earned
    expect(find.textContaining('₦6,000'), findsWidgets); // refunded and net
    expect(find.text('Consult'), findsNWidgets(2));
    expect(find.text('Refund'), findsOneWidget);
  });

  testWidgets('phone width: bottom navigation', (tester) async {
    await _pump(tester, {
      'GET /partner/doctors/mine': (200, [_doctor()]),
      'GET /partner/doctors/d1/consults': (200, [_consult('confirmed')]),
    }, size: _phone);
    expect(find.byKey(const Key('workspace-bar')), findsOneWidget);
    expect(find.byKey(const Key('workspace-sidebar')), findsNothing);
    expect(find.text('Amina Bello'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });
}
