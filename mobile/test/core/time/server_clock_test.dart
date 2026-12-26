import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/time/server_clock.dart';

/// MOB-02 (docs/04): mediana de 5 amostras; o timer usa `deadline − serverNow`.
void main() {
  late int local;
  late ServerClock clock;

  setUp(() {
    local = 1000000;
    clock = ServerClock(localNow: () => local);
  });

  group('MOB-02 mediana de 5 amostras', () {
    test('sem amostra: offset 0 e serverNow = local', () {
      expect(clock.isSynced, isFalse);
      expect(clock.offsetMs, 0);
      expect(clock.serverNowMs(), local);
    });

    test('offset = serverTime − localNow', () {
      clock.addServerTime(local + 5000);
      expect(clock.isSynced, isTrue);
      expect(clock.offsetMs, 5000);
      expect(clock.serverNowMs(), local + 5000);
    });

    test('mediana corta o pico de latência', () {
      for (final o in <int>[100, 5000, 120, 90, 110]) {
        clock.addServerTime(local + o);
      }
      expect(clock.sampleCount, 5);
      expect(clock.offsetMs, 110);
    });

    test('só as últimas 5 contam (a 6ª expulsa a 1ª)', () {
      for (final o in <int>[-9000, 10, 20, 30, 40]) {
        clock.addServerTime(local + o);
      }
      expect(clock.offsetMs, 20);
      clock.addServerTime(local + 50); // sai o -9000
      expect(clock.sampleCount, 5);
      expect(clock.offsetMs, 30);
    });

    test('com número par de amostras usa a média dos dois do meio', () {
      clock.addServerTime(local + 100);
      clock.addServerTime(local + 200);
      expect(clock.offsetMs, 150);
    });

    test('SyncClock: o serverTime vale para o meio da ida e volta', () {
      // enviado em 1000, recebido em 1200, servidor respondeu 5100 → offset = 5100 − 1100.
      clock.addRoundTrip(
        clientSentMs: 1000,
        serverTimeMs: 5100,
        clientReceivedMs: 1200,
      );
      expect(clock.offsetMs, 4000);
    });

    test('reset volta ao relógio local', () {
      clock.addServerTime(local + 700);
      clock.reset();
      expect(clock.isSynced, isFalse);
      expect(clock.offsetMs, 0);
    });
  });

  group('MOB-02 timer = deadline − serverNow', () {
    test('relógio local atrasado: o restante vem do relógio do servidor', () {
      // o aparelho está 5 s atrás do servidor
      clock.addServerTime(local + 5000);
      final deadline = local + 5000 + 10000; // servidor: termina em 10 s
      expect(clock.remaining(deadline), const Duration(seconds: 10));
      local += 4000;
      expect(clock.remaining(deadline), const Duration(seconds: 6));
    });

    test('evento recebido atrasado não reinicia o anel', () {
      clock.addServerTime(local); // offset 0
      final deadline = local + 15000;
      // o app volta do background 8 s depois: o anel mostra 7 s, não 15 s
      local += 8000;
      expect(clock.remaining(deadline), const Duration(seconds: 7));
      expect(
        clock.fractionRemaining(
          startMs: deadline - 15000,
          deadlineMs: deadline,
        ),
        closeTo(7 / 15, 1e-9),
      );
    });

    test('prazo vencido dá zero, nunca negativo', () {
      clock.addServerTime(local);
      expect(clock.remaining(local - 1), Duration.zero);
      expect(
        clock.fractionRemaining(startMs: local - 10, deadlineMs: local - 1),
        0,
      );
    });

    test('fractionRemaining limita em 1 e trata janela vazia', () {
      expect(
        clock.fractionRemaining(startMs: local + 10, deadlineMs: local + 20),
        1,
      );
      expect(clock.fractionRemaining(startMs: local, deadlineMs: local), 0);
    });
  });

  test('relógio local padrão é monotônico', () {
    final now = monotonicLocalClock();
    final a = now();
    final b = now();
    expect(b, greaterThanOrEqualTo(a));
    expect((a - DateTime.now().millisecondsSinceEpoch).abs(), lessThan(5000));
  });

  group('serverNowAcrossSuspendMs (P-90)', () {
    late int mono;
    late int wall;
    late ServerClock clock;

    setUp(() {
      mono = 1000;
      wall = 900000;
      clock = ServerClock(localNow: () => mono, wallNow: () => wall);
    });

    test('sem amostra é igual a serverNowMs', () {
      wall += 5000;
      expect(clock.serverNowAcrossSuspendMs(), clock.serverNowMs());
    });

    test(
      'soma o tempo em que o monotônico ficou parado, até a próxima amostra',
      () {
        clock.addServerTime(50000);
        mono += 10;
        wall += 60010;
        expect(clock.serverNowMs(), 50010);
        expect(clock.serverNowAcrossSuspendMs(), 110010);
        clock.addServerTime(110010);
        expect(clock.samplesSeen, 2);
        expect(clock.serverNowAcrossSuspendMs(), clock.serverNowMs());
      },
    );

    test('relógio de parede ajustado para trás não muda nada', () {
      clock.addServerTime(50000);
      wall -= 3600000;
      expect(clock.serverNowAcrossSuspendMs(), 50000);
    });
  });
}
