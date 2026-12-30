import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/rewards/rewards_api.dart';
import 'package:limiar/features/rewards/rewards_controller.dart';
import 'package:limiar/features/rewards/rewards_screen.dart';
import 'package:limiar/features/table/fx/haptics.dart';
import 'package:limiar/features/table/fx/pop_digits.dart';

import '../../support/fx_fakes.dart';
import '../../support/rewards_fakes.dart';
import '../../support/table_harness.dart';

final int _reset = kRewardsResetMs;

void main() {
  setUpAll(loadAppFonts);

  late FakeRewardsApi api;
  late RecordingSfxBackend sfxBackend;
  late RecordingHaptics hapticSink;
  late int localNow;
  late RewardsController controller;

  setUp(() {
    api = FakeRewardsApi();
    sfxBackend = RecordingSfxBackend();
    hapticSink = RecordingHaptics();
    localNow =
        _reset -
        const Duration(hours: 5, minutes: 4, seconds: 3).inMilliseconds;
    controller = RewardsController(
      api: api,
      clock: ServerClock(localNow: () => localNow),
      sfx: SfxService(backend: sfxBackend),
      haptics: Haptics(hapticSink),
    );
  });

  tearDown(() => controller.dispose());

  Future<void> show(
    WidgetTester tester, {
    Size size = const Size(360, 640),
    double dpr = 2,
    double textScale = 1,
  }) async {
    useScreen(tester, logical: size, dpr: dpr, textScale: textScale);
    await tester.pumpWidget(
      screenHarness(RewardsScreen(controller: controller)),
    );
    await tester.pump();
    // `settleImages` usa `pumpAndSettle`, que não serve aqui: o contador e o pisca de hoje nunca
    // assentam. Decodifica os sprites e avança um quadro.
    await tester.runAsync(() async {
      for (final element in find.byType(Image).evaluate().toList()) {
        await precacheImage((element.widget as Image).image, element);
      }
    });
    await tester.pump(const Duration(milliseconds: 50));
  }

  group('estado dos tiles (só leitura do servidor)', () {
    test('ainda não resgatou hoje: passado, hoje, futuro', () {
      final d = status(streak: 3).dailyLogin;
      expect(
        <DayState>[for (var i = 1; i <= 7; i++) dayStateFor(i, d)],
        <DayState>[
          DayState.claimed,
          DayState.claimed,
          DayState.available,
          DayState.future,
          DayState.future,
          DayState.future,
          DayState.future,
        ],
      );
    });

    test('já resgatou hoje: o dia de hoje também é resgatado', () {
      final d = status(claimed: true, streak: 3).dailyLogin;
      expect(
        <DayState>[for (var i = 1; i <= 7; i++) dayStateFor(i, d)],
        <DayState>[
          DayState.claimed,
          DayState.claimed,
          DayState.claimed,
          DayState.future,
          DayState.future,
          DayState.future,
          DayState.future,
        ],
      );
    });
  });

  test('formatCountdown arredonda para cima e nunca mostra negativo', () {
    expect(
      formatCountdown(const Duration(hours: 5, minutes: 4, seconds: 3)),
      '05:04:03',
    );
    expect(formatCountdown(const Duration(milliseconds: 100)), '00:00:01');
    expect(formatCountdown(Duration.zero), '00:00:00');
  });

  testWidgets('tiles: resgatado com selo, hoje disponível, futuro bloqueado', (
    tester,
  ) async {
    api.statuses.add(status());
    await show(tester);
    for (final d in <int>[1, 2]) {
      expect(find.byKey(Key('day-$d-claimed')), findsOneWidget);
      expect(find.byKey(Key('stamp-$d')), findsOneWidget);
    }
    expect(find.byKey(const Key('day-3-available')), findsOneWidget);
    expect(find.byKey(const Key('stamp-3')), findsNothing);
    for (final d in <int>[4, 5, 6, 7]) {
      expect(find.byKey(Key('day-$d-future')), findsOneWidget);
      expect(find.byKey(Key('moon-$d')), findsOneWidget);
    }
    expect(find.text('Hoje'), findsOneWidget);
    expect(find.text('Dia 3 de 7 · Hoje'), findsOneWidget);
    expect(find.bySemanticsLabel('Dia 4, bloqueado'), findsOneWidget);
    // só o valor de hoje vem do servidor: os outros dias não inventam número
    expect(find.text('300'), findsOneWidget);
    expect(find.text('Resgatar +300'), findsOneWidget);
  });

  testWidgets('contagem usa o ServerClock e avança com o relógio', (
    tester,
  ) async {
    api.statuses.add(status());
    await show(tester);
    expect(
      tester.widget<Text>(find.byKey(const Key('rewards-countdown'))).data,
      '05:04:03',
    );
    localNow += 2000; // o relógio do servidor andou 2 s
    await tester.pump(const Duration(seconds: 1));
    expect(
      tester.widget<Text>(find.byKey(const Key('rewards-countdown'))).data,
      '05:04:01',
    );
  });

  testWidgets('contagem ao zerar pede o status uma vez', (tester) async {
    api.statuses.add(status());
    await show(tester);
    expect(api.statusCalls, 1);
    localNow = _reset + 500;
    await tester.pump(const Duration(seconds: 1));
    await tester.pump(const Duration(seconds: 1));
    expect(api.statusCalls, 2);
  });

  testWidgets('resgatar: pop do saldo com o valor do servidor, SFX e haptic', (
    tester,
  ) async {
    api
      ..statuses.add(status())
      ..claims.add(
        const ClaimOk(ClaimResult(amount: 300, streakDay: 3, balance: 3450)),
      );
    await show(tester);
    PopDigitsState pop() =>
        tester.state<PopDigitsState>(find.byKey(const Key('rewards-balance')));
    expect(pop().shown, 3150);

    // o status de depois do resgate (refresh silencioso) já vem com o novo saldo
    api.statuses
      ..clear()
      ..add(status(claimed: true, balance: 3450));
    await tester.tap(find.text('Resgatar +300'));
    await tester.pump(); // resposta do claim
    await tester.pump(const Duration(milliseconds: 100)); // pop em andamento

    final mid = pop().shown;
    expect(mid, greaterThan(3150));
    expect(mid, lessThan(3450));

    await tester.pump(PopMotion.countUp);
    expect(pop().shown, 3450);
    expect(api.claimCalls, 1);
    expect(sfxBackend.sounds, <Sfx>[Sfx.purchase]);
    expect(hapticSink.fired, <HapticKind>[HapticKind.medium]);
    expect(find.byKey(const Key('day-3-claimed')), findsOneWidget);
    expect(find.text('Resgatado'), findsOneWidget);
  });

  testWidgets('Resgatado não envia de novo', (tester) async {
    api.statuses.add(status(claimed: true));
    await show(tester);
    await tester.tap(find.text('Resgatado'));
    await tester.pump();
    expect(api.claimCalls, 0);
  });

  testWidgets('409 ALREADY_CLAIMED recarrega o estado do servidor, sem som', (
    tester,
  ) async {
    api
      ..statuses.add(status())
      ..claims.add(const ClaimAlready());
    await show(tester);
    api.statuses
      ..clear()
      ..add(status(claimed: true));
    await tester.tap(find.text('Resgatar +300'));
    await tester.pump();
    await tester.pump();
    expect(find.text('Resgatado'), findsOneWidget);
    expect(sfxBackend.played, isEmpty);
    expect(hapticSink.fired, isEmpty);
  });

  testWidgets('falha do resgate mostra erro e mantém o botão', (tester) async {
    api
      ..statuses.add(status())
      ..claims.add(const ClaimFailed(true));
    await show(tester);
    await tester.tap(find.text('Resgatar +300'));
    await tester.pump();
    await tester.pump();
    expect(find.text(kRewardsNetworkError), findsOneWidget);
    expect(find.text('Resgatar +300'), findsOneWidget);
    expect(sfxBackend.played, isEmpty);
  });

  testWidgets('sem rede no primeiro carregamento: erro e tentar de novo', (
    tester,
  ) async {
    api.statuses.add(const RestNetworkException('timeout'));
    await show(tester);
    expect(find.text(kRewardsNetworkError), findsOneWidget);
    expect(find.text('Tentar de novo'), findsOneWidget);
  });

  testWidgets('um toque duplo não envia dois resgates', (tester) async {
    api
      ..statuses.add(status())
      ..claims.add(
        const ClaimOk(ClaimResult(amount: 300, streakDay: 3, balance: 3450)),
      )
      ..holdClaim = Completer<void>();
    await show(tester);
    await tester.tap(find.text('Resgatar +300'));
    await tester.pump();
    await tester.tap(find.text('Resgatar +300'), warnIfMissed: false);
    await tester.pump();
    expect(api.claimCalls, 1);
    api.holdClaim!.complete();
    await tester.pump();
  });

  testWidgets('voltar chama o onBack', (tester) async {
    api.statuses.add(status());
    var backs = 0;
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    await tester.pumpWidget(
      screenHarness(
        RewardsScreen(controller: controller, onBack: () => backs++),
      ),
    );
    await tester.pump();
    await tester.tap(find.byKey(const Key('scene-back')));
    expect(backs, 1);
  });

  group('goldens', () {
    const screens = <(String, Size, double, List<double>)>[
      ('360x640', Size(360, 640), 2, <double>[1.0, 1.3]),
      ('430x932', Size(430, 932), 3, <double>[1.0]),
    ];
    for (final (name, size, dpr, scales) in screens) {
      for (final scale in scales) {
        final tag = scale == 1.0 ? '1_0' : '1_3';
        testWidgets('recompensas $name, texto $scale', (tester) async {
          api.statuses.add(status());
          await show(tester, size: size, dpr: dpr, textScale: scale);
          expect(tester.takeException(), isNull);
          await expectLater(
            find.byType(RewardsScreen),
            matchesGoldenFile('goldens/recompensas_${name}_texto$tag.png'),
          );
        });
      }
    }
    testWidgets('recompensas já resgatadas 360x640', (tester) async {
      api.statuses.add(status(claimed: true, streak: 7, adsUsed: 3));
      await show(tester);
      await expectLater(
        find.byType(RewardsScreen),
        matchesGoldenFile('goldens/recompensas_resgatadas_360x640.png'),
      );
    });
  });
}
