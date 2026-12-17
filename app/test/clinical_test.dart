import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/core/format.dart';

import 'support/harness.dart';

const _tall = Size(430, 1600);

Map<String, Object?> _consult({required String status, required DateTime startsAt, String mode = 'chat'}) => {
  'id': 'c1',
  'doctorId': 'd1',
  'doctorName': 'Dr. Ada Okafor',
  'specialty': 'General Practice',
  'startsAt': startsAt.toUtc().toIso8601String(),
  'endsAt': startsAt.add(const Duration(minutes: 30)).toUtc().toIso8601String(),
  'mode': mode,
  'status': status,
  'feeKobo': 800000,
  'reason': 'Headaches',
  'notes': null,
  'expiresAt': null,
  'joinOpensAt': startsAt.subtract(const Duration(minutes: 10)).toUtc().toIso8601String(),
};

Map<String, Object?> _test(String id, String lab, String name, {int fasting = 0}) => {
  'id': id,
  'labId': 'lab-$lab',
  'labName': '$lab Diagnostics',
  'name': name,
  'sampleType': 'blood',
  'fastingHours': fasting,
  'turnaroundHours': 24,
  'priceKobo': 700000,
  'isPackage': false,
  'homeCollection': true,
};

void main() {
  testWidgets('book a doctor: pick a time, pay, land on the consultation', (tester) async {
    final slot = DateTime.now().toUtc().add(const Duration(days: 1));
    final start = DateTime.utc(slot.year, slot.month, slot.day, 9);
    final api = await pumpApp(
      tester,
      size: _tall,
      tokens: const Tokens('a', 'r'),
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
        'GET /doctors/d1/slots': (
          200,
          [
            {'startsAt': start.toIso8601String(), 'endsAt': start.add(const Duration(minutes: 30)).toIso8601String()},
          ],
        ),
        'POST /consults': (201, {'id': 'c1', 'status': 'pending_payment', 'feeKobo': 800000, 'expiresAt': null}),
        'POST /consults/c1/pay': (200, {'reference': 'ref1', 'authorizationUrl': '/api/v1/dev/payments/ref1/succeed', 'amountKobo': 800000}),
        'POST /dev/payments/ref1/succeed': (204, null),
        'GET /consults/c1': (200, _consult(status: 'confirmed', startsAt: start)),
      },
    );

    await goTo(tester, '/doctors');
    expect(find.text('Dr. Ada Okafor'), findsOneWidget);
    expect(find.text('Video call'), findsNothing); // video is not offered until the API enables it
    await tester.tap(find.text('Dr. Ada Okafor'));
    await tester.pumpAndSettle();

    // Pick tomorrow, then the 10:00 (Abuja) slot.
    await tester.tap(find.text('${toWat(start).day}'));
    await tester.pumpAndSettle();
    await tester.tap(find.text(watTime(start)));
    await tester.pumpAndSettle();
    await tester.tap(find.textContaining('Book ${watTime(start)}'));
    await tester.pumpAndSettle();

    expect(api.calls, containsAllInOrder(['POST /consults', 'POST /consults/c1/pay', 'POST /dev/payments/ref1/succeed', 'GET /consults/c1']));
    expect(find.text('Consultation'), findsOneWidget);
    expect(find.textContaining('Chat opens at'), findsOneWidget);
  });

  testWidgets('booking for a child: the picker appears, sends who it is for, and the consult says so', (tester) async {
    final slot = DateTime.now().toUtc().add(const Duration(days: 1));
    final start = DateTime.utc(slot.year, slot.month, slot.day, 9);
    final api = await pumpApp(
      tester,
      size: _tall,
      tokens: const Tokens('a', 'r'),
      extra: {
        'GET /me/dependants': (
          200,
          [
            {'id': 'dep1', 'fullName': 'Chidi Okonkwo', 'relationship': 'Child', 'dateOfBirth': '2018-03-02', 'sex': 'M'},
          ],
        ),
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
              'languages': ['en'],
              'feeKobo': 800000,
              'rating': 4.8,
              'modes': ['chat'],
            },
          ],
        ),
        'GET /doctors/d1/slots': (
          200,
          [
            {'startsAt': start.toIso8601String(), 'endsAt': start.add(const Duration(minutes: 30)).toIso8601String()},
          ],
        ),
        'POST /consults': (201, {'id': 'c1', 'status': 'pending_payment', 'feeKobo': 800000, 'expiresAt': null}),
        'POST /consults/c1/pay': (200, {'reference': 'ref1', 'authorizationUrl': '/api/v1/dev/payments/ref1/succeed', 'amountKobo': 800000}),
        'POST /dev/payments/ref1/succeed': (204, null),
        'GET /consults/c1': (200, {..._consult(status: 'confirmed', startsAt: start), 'forLabel': 'Chidi Okonkwo, child, 8 yrs'}),
      },
    );
    await goTo(tester, '/doctors');
    await tester.tap(find.text('Dr. Ada Okafor'));
    await tester.pumpAndSettle();
    expect(find.text('Who is this for?'), findsOneWidget);
    expect(tester.widget<ChoiceChip>(find.byKey(const Key('for-me'))).selected, isTrue); // the patient by default

    await tester.tap(find.text('${toWat(start).day}'));
    await tester.pumpAndSettle();
    await tester.tap(find.text(watTime(start)));
    await tester.pumpAndSettle();
    await tester.ensureVisible(find.byKey(const Key('for-dep1')));
    await tester.tap(find.byKey(const Key('for-dep1')));
    await tester.pumpAndSettle();
    await tester.ensureVisible(find.textContaining('Book ${watTime(start)}'));
    await tester.tap(find.textContaining('Book ${watTime(start)}'));
    await tester.pumpAndSettle();

    expect((api.bodies['POST /consults']! as Map)['dependantId'], 'dep1');
    expect(find.text('For Chidi Okonkwo, child, 8 yrs'), findsOneWidget);
  });

  testWidgets('without anyone on the list, booking does not ask who it is for', (tester) async {
    await pumpApp(
      tester,
      size: _tall,
      tokens: const Tokens('a', 'r'),
      extra: {
        'GET /me/dependants': (200, <Object>[]),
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
              'languages': ['en'],
              'feeKobo': 800000,
              'rating': 4.8,
              'modes': ['chat'],
            },
          ],
        ),
        'GET /doctors/d1/slots': (200, <Object>[]),
      },
    );
    await goTo(tester, '/doctors');
    await tester.tap(find.text('Dr. Ada Okafor'));
    await tester.pumpAndSettle();
    expect(find.text('Who is this for?'), findsNothing);
  });

  testWidgets('consult chat shows both sides and sends a message', (tester) async {
    final start = DateTime.now().toUtc().subtract(const Duration(minutes: 5));
    final api = await pumpApp(
      tester,
      size: _tall,
      tokens: const Tokens('a', 'r'),
      extra: {
        'GET /consults/c1': (200, _consult(status: 'in_progress', startsAt: start)),
        'GET /consults/c1/messages': (
          200,
          [
            {'id': 1, 'senderUserId': 'u1', 'senderRole': 'patient', 'body': 'Good morning doctor', 'createdAt': start.toIso8601String()},
            {
              'id': 2,
              'senderUserId': 'u2',
              'senderRole': 'doctor',
              'body': 'Good morning. How long have you had the headaches?',
              'createdAt': start.toIso8601String(),
            },
          ],
        ),
        'POST /consults/c1/messages': (
          201,
          {'id': 3, 'senderUserId': 'u1', 'senderRole': 'patient', 'body': 'About a week', 'createdAt': DateTime.now().toUtc().toIso8601String()},
        ),
      },
    );

    await goTo(tester, '/consults/c1/chat');
    expect(find.text('Good morning doctor'), findsOneWidget);
    expect(find.text('Doctor'), findsOneWidget);

    await tester.enterText(find.byType(TextField), 'About a week');
    await tester.tap(find.byTooltip('Send'));
    await tester.pumpAndSettle();
    expect(api.calls, contains('POST /consults/c1/messages'));
    expect(find.text('About a week'), findsOneWidget);
  });

  testWidgets('lab basket keeps to one lab per booking', (tester) async {
    await pumpApp(
      tester,
      size: _tall,
      tokens: const Tokens('a', 'r'),
      extra: {
        'GET /labs/tests': (200, [_test('t1', 'Wuse', 'Full Blood Count'), _test('t2', 'Garki', 'Lipid Profile', fasting: 10)]),
      },
    );

    await goTo(tester, '/labs');
    await tester.tap(find.text('Full Blood Count'));
    await tester.pumpAndSettle();
    expect(find.text('1 test · Wuse Diagnostics'), findsOneWidget);

    await tester.tap(find.text('Lipid Profile'));
    await tester.pumpAndSettle();
    expect(find.textContaining('One booking is with one lab'), findsOneWidget);
    expect(find.text('1 test · Wuse Diagnostics'), findsOneWidget);
  });

  testWidgets('released lab results are listed with the progress complete', (tester) async {
    final window = DateTime.now().toUtc().subtract(const Duration(days: 1));
    await pumpApp(
      tester,
      size: _tall,
      tokens: const Tokens('a', 'r'),
      extra: {
        'GET /lab-bookings/b1': (
          200,
          {
            'id': 'b1',
            'labId': 'lab-Wuse',
            'labName': 'Wuse Diagnostics',
            'mode': 'home',
            'windowStart': window.toIso8601String(),
            'windowEnd': window.add(const Duration(hours: 2)).toIso8601String(),
            'status': 'results_ready',
            'totalKobo': 700000,
            'tests': 'Full Blood Count',
            'expiresAt': null,
          },
        ),
        'GET /lab-bookings/b1/results': (
          200,
          [
            {'id': 'r1', 'contentType': 'application/pdf', 'releasedAt': DateTime.now().toUtc().toIso8601String()},
          ],
        ),
      },
    );

    await goTo(tester, '/lab-bookings/b1');
    expect(find.text('Result 1'), findsOneWidget);
    expect(find.byIcon(Icons.picture_as_pdf_outlined), findsOneWidget);
    expect(find.text('Results ready'), findsWidgets);
    expect(find.text('Talk to a doctor'), findsOneWidget);
  });
}
