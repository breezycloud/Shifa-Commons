import 'dart:convert';
import 'dart:typed_data';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/misc.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/auth/token_store.dart';
import 'package:healthmarket/features/profile/profile_providers.dart';

import 'support/harness.dart';

const _phone = Size(390, 844);
const _signedIn = Tokens('a', 'r');

Future<FakeApi> _pump(WidgetTester tester, String location, Map<String, (int, Object?)> routes, {List<Override> overrides = const []}) async {
  final api = await pumpApp(tester, size: _phone, tokens: _signedIn, extra: routes, overrides: overrides);
  await goTo(tester, location);
  return api;
}

Future<void> _tap(WidgetTester tester, Finder f) async {
  if (f.evaluate().isEmpty) await tester.scrollUntilVisible(f, 200, scrollable: find.byType(Scrollable).first); // lazily built list
  await tester.ensureVisible(f);
  await tester.pumpAndSettle();
  await tester.tap(f);
  await tester.pumpAndSettle();
}

void main() {
  testWidgets('profile: the account links open the details, health, people and privacy screens', (tester) async {
    await _pump(tester, '/profile', {
      'GET /me/health-profile': (
        200,
        {'allergies': null, 'conditions': null, 'medications': null, 'bloodGroup': null, 'genotype': null, 'updatedAt': null},
      ),
      'GET /me/dependants': (200, <Object>[]),
      'GET /me/consents': (200, <Object>[]),
    });
    for (final (link, opens) in [
      ('Your details', 'Full name'),
      ('Health profile', 'Allergies'),
      ('People you care for', 'Add person'),
      ('Privacy and data', 'Download my data'),
    ]) {
      await _tap(tester, find.text(link).last);
      expect(find.text(opens), findsWidgets, reason: link);
      await tester.pageBack();
      await tester.pumpAndSettle();
    }
  });

  testWidgets('profile: a saved address can be removed after confirming', (tester) async {
    final api = await _pump(tester, '/profile', {
      'GET /me/addresses': (
        200,
        [
          {
            'id': 'a1',
            'label': 'Home',
            'line1': 'Plot 9, Aminu Kano Cres',
            'landmark': null,
            'area': 'Wuse 2',
            'lat': 9.07,
            'lng': 7.47,
            'isDefault': true,
          },
        ],
      ),
      'DELETE /me/addresses/a1': (204, null),
    });
    await _tap(tester, find.byTooltip('Remove Home'));
    expect(find.text('Remove this address?'), findsOneWidget);
    await _tap(tester, find.widgetWithText(FilledButton, 'Remove'));
    expect(api.calls, contains('DELETE /me/addresses/a1'));
  });

  testWidgets('your details: loads what is saved, validates the email, saves, and explains a clash', (tester) async {
    final api = await _pump(tester, '/profile/edit', {'PUT /me': (204, null)});
    expect(find.widgetWithText(TextFormField, 'Amina Bello'), findsOneWidget);

    await tester.enterText(find.byKey(const Key('email')), 'not-an-email');
    await _tap(tester, find.text('Save'));
    expect(find.text('Enter a valid email address'), findsOneWidget);
    expect(api.calls, isNot(contains('PUT /me')));

    await tester.enterText(find.byKey(const Key('name')), 'Amina B. Bello');
    await tester.enterText(find.byKey(const Key('email')), 'amina@example.com');
    await _tap(tester, find.text('Male'));
    await _tap(tester, find.text('Save'));
    expect(api.bodies['PUT /me'], {'fullName': 'Amina B. Bello', 'email': 'amina@example.com', 'dateOfBirth': null, 'sex': 'M'});
    expect(find.text('Saved'), findsOneWidget); // back on the profile screen
  });

  testWidgets('your details: an email another account uses is explained, and nothing is lost', (tester) async {
    await _pump(tester, '/profile/edit', {
      'PUT /me': (409, {'title': 'That email address is already used by another account.', 'code': 'email_in_use', 'status': 409}),
    });
    await tester.enterText(find.byKey(const Key('email')), 'taken@example.com');
    await _tap(tester, find.text('Save'));
    expect(find.text('That email address is already used by another account.'), findsOneWidget);
    expect(find.text('Full name'), findsOneWidget); // still on the form
  });

  testWidgets('health profile: loads, saves what was entered, and leaves empty boxes unset', (tester) async {
    final api = await _pump(tester, '/profile/health', {
      'GET /me/health-profile': (
        200,
        {'allergies': 'Penicillin', 'conditions': null, 'medications': null, 'bloodGroup': 'A+', 'genotype': null, 'updatedAt': null},
      ),
      'PUT /me/health-profile': (204, null),
    });
    expect(find.text('Penicillin'), findsOneWidget);
    expect(find.text('A+'), findsOneWidget);
    expect(find.textContaining('Only you can read it'), findsOneWidget);

    await tester.enterText(find.byKey(const Key('allergies')), 'Penicillin, peanuts ');
    await tester.enterText(find.byKey(const Key('medications')), 'Salbutamol inhaler');
    await _tap(tester, find.byKey(const Key('genotype')));
    await _tap(tester, find.text('AS').last);
    await _tap(tester, find.text('Save'));
    expect(api.bodies['PUT /me/health-profile'], {
      'allergies': 'Penicillin, peanuts',
      'conditions': null,
      'medications': 'Salbutamol inhaler',
      'bloodGroup': 'A+',
      'genotype': 'AS',
      'updatedAt': null,
    });
  });

  testWidgets('people you care for: lists them and adds another', (tester) async {
    final api = await _pump(tester, '/profile/people', {
      'GET /me/dependants': (
        200,
        [
          {'id': 'd1', 'fullName': 'Ngozi Bello', 'relationship': 'Parent', 'dateOfBirth': '1958-02-11', 'sex': 'F'},
        ],
      ),
      'POST /me/dependants': (201, {'id': 'd2', 'fullName': 'Chidi Bello', 'relationship': 'Child', 'dateOfBirth': null, 'sex': null}),
    });
    expect(find.text('Ngozi Bello'), findsOneWidget);
    expect(find.text('Parent · born 1958-02-11'), findsOneWidget);

    await _tap(tester, find.text('Add person'));
    await _tap(tester, find.widgetWithText(FilledButton, 'Add'));
    expect(find.text('Enter their full name.'), findsOneWidget);
    expect(api.calls, isNot(contains('POST /me/dependants')));

    await tester.enterText(find.byKey(const Key('dependantName')), 'Chidi Bello');
    await _tap(tester, find.widgetWithText(FilledButton, 'Add'));
    expect(api.bodies['POST /me/dependants'], {'fullName': 'Chidi Bello', 'relationship': 'Child', 'dateOfBirth': null, 'sex': null});
  });

  testWidgets('people you care for: a person can be removed after confirming', (tester) async {
    final api = await _pump(tester, '/profile/people', {
      'GET /me/dependants': (
        200,
        [
          {'id': 'd1', 'fullName': 'Ngozi Bello', 'relationship': 'Parent', 'dateOfBirth': null, 'sex': 'F'},
        ],
      ),
      'DELETE /me/dependants/d1': (204, null),
    });
    await _tap(tester, find.byTooltip('Remove Ngozi Bello'));
    expect(find.text('Remove Ngozi Bello?'), findsOneWidget);
    await _tap(tester, find.widgetWithText(FilledButton, 'Remove'));
    expect(api.calls, contains('DELETE /me/dependants/d1'));
  });

  testWidgets('privacy: consents start off unless granted, and each switch records the choice', (tester) async {
    final api = await _pump(tester, '/profile/privacy', {
      'GET /me/consents': (
        200,
        [
          {'purpose': 'marketing', 'granted': true, 'version': '1', 'at': '2026-11-03T10:00:00Z'},
        ],
      ),
      'POST /me/consents': (204, null),
    });
    expect(tester.widget<SwitchListTile>(find.byKey(const Key('consent-marketing'))).value, isTrue);
    expect(tester.widget<SwitchListTile>(find.byKey(const Key('consent-assistant'))).value, isFalse);

    await _tap(tester, find.byKey(const Key('consent-assistant')));
    expect(api.bodies['POST /me/consents'], {'purpose': 'ai_profile_context', 'granted': true, 'version': '1'});
    await _tap(tester, find.byKey(const Key('consent-marketing')));
    expect(api.bodies['POST /me/consents'], {'purpose': 'marketing', 'granted': false, 'version': '1'});
  });

  testWidgets('notifications: defaults load, each choice is saved, and turning everything off warns', (tester) async {
    final api = await _pump(tester, '/profile/notifications', {
      'GET /me/notification-settings': (200, {'push': true, 'sms': 'all'}),
      'PUT /me/notification-settings': (200, {'push': true, 'sms': 'important'}),
    });
    expect(tester.widget<SwitchListTile>(find.byKey(const Key('notify-push'))).value, isTrue);
    expect(find.byKey(const Key('notify-warning')), findsNothing);

    api.routes['GET /me/notification-settings'] = (200, {'push': true, 'sms': 'important'}); // what the server now holds
    await _tap(tester, find.byKey(const Key('sms-important')));
    expect(api.bodies['PUT /me/notification-settings'], {'push': true, 'sms': 'important'});

    api.routes['GET /me/notification-settings'] = (200, {'push': false, 'sms': 'off'});
    await _tap(tester, find.byKey(const Key('notify-push')));
    expect(api.bodies['PUT /me/notification-settings'], {'push': false, 'sms': 'important'});
    expect(find.byKey(const Key('notify-warning')), findsOneWidget);
  });

  testWidgets('privacy: the data export is saved as a JSON file', (tester) async {
    String? savedName;
    Uint8List? savedBytes;
    await _pump(
      tester,
      '/profile/privacy',
      {
        'GET /me/consents': (200, <Object>[]),
        'GET /me/data-export': (
          200,
          {
            'userId': 'u1',
            'orders': [
              {'id': 'o1'},
            ],
          },
        ),
      },
      overrides: [
        dataSaverProvider.overrideWithValue((name, bytes) async {
          savedName = name;
          savedBytes = bytes;
          return true;
        }),
      ],
    );
    await _tap(tester, find.byKey(const Key('download')));
    expect(savedName, 'shifa-my-data.json');
    expect(jsonDecode(utf8.decode(savedBytes!)), {
      'userId': 'u1',
      'orders': [
        {'id': 'o1'},
      ],
    });
    expect(find.text('Your data was saved.'), findsOneWidget);
  });

  testWidgets('privacy: deleting needs the word typed, then erases and signs out', (tester) async {
    final api = await _pump(tester, '/profile/privacy', {'GET /me/consents': (200, <Object>[]), 'POST /me/delete-account': (204, null)});
    await _tap(tester, find.byKey(const Key('delete')));
    expect(find.text('Delete your account?'), findsOneWidget);
    expect(tester.widget<FilledButton>(find.byKey(const Key('confirmDelete'))).onPressed, isNull);

    await tester.enterText(find.byKey(const Key('deleteWord')), 'delete');
    await tester.pumpAndSettle();
    expect(tester.widget<FilledButton>(find.byKey(const Key('confirmDelete'))).onPressed, isNull); // case matters

    await tester.enterText(find.byKey(const Key('deleteWord')), 'DELETE');
    await tester.pumpAndSettle();
    await tester.tap(find.byKey(const Key('confirmDelete')));
    await tester.pumpAndSettle();

    expect(api.bodies['POST /me/delete-account'], {'confirm': 'DELETE'});
    expect(find.text('Send code'), findsOneWidget); // back at sign-in
  });

  testWidgets('privacy: an account with something in progress is not deleted, and says why', (tester) async {
    final api = await _pump(tester, '/profile/privacy', {
      'GET /me/consents': (200, <Object>[]),
      'POST /me/delete-account': (
        409,
        {'title': 'You have an order in progress. Delete your account once it is finished.', 'code': 'open_obligations', 'status': 409},
      ),
    });
    await _tap(tester, find.byKey(const Key('delete')));
    await tester.enterText(find.byKey(const Key('deleteWord')), 'DELETE');
    await tester.pumpAndSettle();
    await tester.tap(find.byKey(const Key('confirmDelete')));
    await tester.pumpAndSettle();

    expect(api.calls, contains('POST /me/delete-account'));
    expect(find.textContaining('order in progress'), findsOneWidget);
    expect(find.text('Download my data'), findsOneWidget); // still signed in, still on the screen
  });
}
