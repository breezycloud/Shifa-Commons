import 'package:dio/dio.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:healthmarket/core/api/api_error.dart';
import 'package:healthmarket/core/api/models.dart';
import 'package:healthmarket/core/polling.dart';
import 'package:healthmarket/features/refills/refill_providers.dart';
import 'package:healthmarket/core/auth/auth_controller.dart';
import 'package:healthmarket/core/format.dart';

void main() {
  group('Nigerian phone numbers', () {
    test('accept the common ways people type them', () {
      for (final input in ['08031234567', '0803 123 4567', '8031234567', '2348031234567', '+234 803 123 4567', '+234-803-123-4567']) {
        expect(normaliseNigerianPhone(input), '+2348031234567', reason: input);
      }
    });

    test('reject landlines, short numbers and foreign numbers', () {
      for (final input in ['0803123456', '09012', '+14155550123', '0603123456', 'abc']) {
        expect(normaliseNigerianPhone(input), isNull, reason: input);
      }
    });
  });

  group('Money and dates', () {
    test('kobo display as naira', () {
      expect(naira(1120000), '₦11,200');
      expect(naira(35850), '₦358.50');
      expect(naira(0), '₦0');
    });

    test('times show in Abuja time (UTC+1)', () {
      expect(watDateTime(DateTime.utc(2026, 11, 6, 8, 30)), 'Fri 6 Nov, 9:30 AM');
    });

    test('status codes read as words', () {
      expect(humanStatus('pending_payment'), 'Awaiting payment');
      expect(humanStatus('out_for_delivery'), 'On the way');
      expect(humanStatus('ready'), 'Ready');
    });
  });

  group('API errors', () {
    DioException problem(int status, Map<String, dynamic> body) => DioException(
      requestOptions: RequestOptions(path: '/x'),
      response: Response(
        requestOptions: RequestOptions(path: '/x'),
        statusCode: status,
        data: body,
      ),
    );

    test('problem details keep the stable code and the message', () {
      final e = ApiException.from(problem(422, {'title': 'Attach an approved prescription.', 'code': 'prescription_required', 'status': 422}));
      expect(e.code, 'prescription_required');
      expect(e.message, 'Attach an approved prescription.');
    });

    test('validation errors surface the first field message', () {
      final e = ApiException.from(
        problem(400, {
          'title': 'One or more validation errors occurred.',
          'errors': {
            'Phone': ['Use a Nigerian mobile number like +2348031234567.'],
          },
        }),
      );
      expect(e.message, 'Use a Nigerian mobile number like +2348031234567.');
      expect(e.fieldErrors['Phone'], isNotEmpty);
    });

    test('no response means no connection', () {
      final e = ApiException.from(
        DioException(
          requestOptions: RequestOptions(path: '/x'),
          type: DioExceptionType.connectionError,
        ),
      );
      expect(e.isNetwork, isTrue);
    });
  });

  test('order payload from the API parses', () {
    // Shape captured from the running API (POST /orders).
    final o = Order.fromJson({
      'id': '01a19bf0-b052-7190-9989-c64f9128d95f',
      'pharmacyId': '0190a001-0000-7000-8000-000000000001',
      'pharmacyName': 'Wuse Care Pharmacy',
      'status': 'pending_payment',
      'fulfilment': 'delivery',
      'deliveryAddress': {'line1': 'Plot 14, Adetokunbo Ademola Cres', 'landmark': 'near Sheraton', 'lat': 9.07, 'lng': 7.485},
      'prescriptionId': null,
      'subtotalKobo': 2390000,
      'deliveryKobo': 80000,
      'serviceFeeKobo': 35850,
      'totalKobo': 2505850,
      'handoverCode': '4729',
      'createdAt': '2026-11-02T11:06:44.68799+00:00',
      'items': [
        {
          'productId': '0190a002-0000-7000-8000-000000000001',
          'productName': 'Paracetamol 500mg',
          'unitPriceKobo': 150000,
          'qty': 1,
          'rxRequired': false,
        },
      ],
      'history': [
        {'fromStatus': null, 'toStatus': 'pending_payment', 'note': null, 'at': '2026-11-02T11:06:44.68799+00:00'},
      ],
    });
    expect(o.totalKobo, o.subtotalKobo + o.deliveryKobo + o.serviceFeeKobo);
    expect(o.deliveryLine, 'Plot 14, Adetokunbo Ademola Cres');
    expect(o.items.single.productName, 'Paracetamol 500mg');
  });

  test('refill plan and delivery tracking payloads from the API parse', () {
    final plan = RefillPlan.fromJson({
      'id': 'pl1',
      'pharmacyId': 'p1',
      'pharmacyName': 'Wuse Care Pharmacy',
      'prescriptionId': null,
      'items': [
        {'productId': 'x1', 'name': 'Amlodipine', 'qty': 2},
      ],
      'intervalDays': 30,
      'nextRunOn': '2026-11-20',
      'status': 'active',
      'holdReason': 'price_increase',
      'lastSubtotalKobo': 500000,
      'maxPriceIncreasePercent': 10,
      'paymentAuthorizationId': 'pm1',
      'deliveryLine': 'Plot 9, Aminu Kano Cres',
      'createdAt': '2026-11-02T11:06:44+00:00',
    });
    expect(plan.onHold, isTrue);
    expect((plan.nextRunOn.year, plan.nextRunOn.month, plan.nextRunOn.day), (2026, 11, 20));
    expect(explainHold(plan).$2, HoldFix.acceptPrice);

    final pending = Tracking.fromJson({
      'jobId': 'j1',
      'status': 'pending',
      'pickupLat': 9.07,
      'pickupLng': 7.47,
      'dropoffLat': 9.08,
      'dropoffLng': 7.48,
      'riderLat': null,
      'riderLng': null,
      'riderSeenAt': null,
      'pickedUpAt': null,
      'deliveredAt': null,
    });
    expect(pending.hasRider, isFalse);
    final moving = pending.withRider(9.075, 7.475, DateTime.utc(2026, 11, 2, 12));
    expect((moving.hasRider, moving.dropoffLat), (true, 9.08));
  });

  testWidgets('status polling is fast while payment confirms, then slows down', (tester) async {
    var status = 'pending_payment';
    var reads = 0;
    final timer = pollStatus(status: () => status, moving: (s) => s != 'completed', refresh: () => reads++, every: const Duration(seconds: 15));

    await tester.pump(const Duration(seconds: 9));
    expect(reads, 3); // every 3 s while awaiting payment

    status = 'confirmed';
    await tester.pump(const Duration(seconds: 12)); // ticks 4-7: only tick 5 (15 s) refreshes
    expect(reads, 4);

    status = 'completed';
    await tester.pump(const Duration(seconds: 30));
    expect(reads, 4); // finished: no more reads
    timer.cancel();
  });

  test('order reference matches the API (#last 6 hex) and never throws', () {
    expect(orderRef('01a19ff2-008f-7383-9ae5-3a33819ec089'), '#9EC089');
    expect(orderRef('o1'), '#O1');
  });

  test('emergency reply carries the numbers to call', () {
    final r = AssistantReply.fromJson({
      'messageId': 1,
      'kind': 'emergency',
      'text': 'Chest pain can be a heart attack.',
      'citations': [],
      'emergency': {
        'category': 'cardiac',
        'advice': 'Chest pain can be a heart attack.',
        'numbers': ['112'],
      },
      'offerDoctor': false,
    });
    expect(r.isEmergency, isTrue);
    expect(r.emergencyNumbers, ['112']);
  });
}
