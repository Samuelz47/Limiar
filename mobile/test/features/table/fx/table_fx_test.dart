import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/table/fx/fx_overlay.dart';
import 'package:limiar/features/table/fx/haptics.dart';
import 'package:limiar/features/table/fx/juice_settings.dart';
import 'package:limiar/features/table/fx/limit_roll.dart';
import 'package:limiar/features/table/fx/pop_digits.dart';
import 'package:limiar/features/table/fx/table_fx.dart';
import 'package:limiar/features/table/layout/table_clock.dart';
import 'package:limiar/features/table/layout/table_screen.dart';
import 'package:limiar/features/table/state/table_store.dart';
import 'package:limiar/features/table/widgets/action_bar.dart';
import 'package:limiar/features/table/widgets/bet_sheet.dart';
import 'package:limiar/features/table/widgets/card_widget.dart';
import 'package:limiar/features/table/widgets/settings_sheet.dart';

import '../../../support/fx_fakes.dart';
import '../../../support/table_harness.dart';

/// Relógio das fixtures (o `serverTime` é fixo na gravação).
const int kFixtureNow = 1796320800000;

/// Mesa ao vivo: `TableStore` real alimentado por [events], som e haptics gravados.
class _Live {
  _Live() : clock = ServerClock(localNow: () => kFixtureNow);

  final StreamController<EventEnvelope> events =
      StreamController<EventEnvelope>(sync: true);
  final RecordingSfxBackend sfx = RecordingSfxBackend();
  final RecordingHaptics haptics = RecordingHaptics();
  final ServerClock clock;

  Widget build() => ProviderScope(
    overrides: [
      tableEventsProvider.overrideWithValue(events.stream),
      serverClockProvider.overrideWithValue(clock),
      sfxBackendProvider.overrideWithValue(sfx),
      hapticsSinkProvider.overrideWithValue(haptics),
    ],
    child: Directionality(
      textDirection: TextDirection.ltr,
      child: Builder(
        builder: (context) => MediaQuery.fromView(
          view: View.of(context),
          child: const PixelGrid(child: TableScreen()),
        ),
      ),
    ),
  );

  Future<void> mount(WidgetTester tester) async {
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    await tester.pumpWidget(build());
  }

  ProviderContainer container(WidgetTester tester) =>
      ProviderScope.containerOf(tester.element(find.byType(TableScreen)));

  TableFxState fx(WidgetTester tester) =>
      tester.state<TableFxState>(find.byType(TableFx));

  /// Manda cada evento e espera [gap] antes do próximo.
  Future<void> replay(
    WidgetTester tester,
    List<EventEnvelope> list, {
    Duration gap = const Duration(milliseconds: 700),
  }) async {
    for (final e in list) {
      events.add(e);
      await tester.pump(gap);
    }
  }

  Future<void> close(WidgetTester tester) async {
    // Desmonta a mesa (cancela timers e a assinatura do store). O `close()` do controller não é
    // aguardado: com a assinatura já cancelada, o `done` não completa na zona falsa do teste.
    await tester.pumpWidget(const SizedBox.shrink());
  }
}

void main() {
  testWidgets(
    'replay com tempo entre eventos: os sons tocam na ordem, sem fast-forward',
    (tester) async {
      final live = _Live();
      await live.mount(tester);
      await live.replay(tester, fixtureEvents('03-showdown-sem-apostas'));
      final s = live.sfx.sounds;
      expect(s.first, Sfx.shuffle);
      expect(s, containsAll(<Sfx>[Sfx.deal, Sfx.flip, Sfx.check, Sfx.turn]));
      expect(s.indexOf(Sfx.win), greaterThan(s.lastIndexOf(Sfx.check)));
      expect(live.fx(tester).queue.fastForwards, 0);
      expect(live.haptics.fired, contains(HapticKind.medium)); // seu turno
      expect(live.haptics.fired, contains(HapticKind.heavy)); // vitória
      await live.close(tester);
    },
  );

  testWidgets(
    'atraso > 1,5 s: fast-forward, e o estado já é o do último evento '
    '(a fila nunca segura o estado)',
    (tester) async {
      final live = _Live();
      await live.mount(tester);
      final all = fixtureEvents('05-raise');
      for (final e in all) {
        live.events.add(e); // tudo de uma vez: a fila acumula
      }
      final c = live.container(tester);
      expect(c.read(tableStoreProvider)!.stateVersion, all.last.stateVersion);
      final fx = live.fx(tester);
      expect(fx.queue.fastForwards, greaterThan(0));
      expect(
        fx.queue.backlog,
        lessThanOrEqualTo(const Duration(milliseconds: 1500)),
      );
      await tester.pump();
      // terminou tudo: sem fichas no ar depois do flush e os números já no valor final
      await tester.pump(const Duration(seconds: 2));
      final overlay = tester.state<FxOverlayState>(find.byType(FxOverlay));
      expect(overlay.flyingChips, 0);
      for (final pop in tester.stateList<PopDigitsState>(
        find.byType(PopDigits),
      )) {
        expect(pop.shown, pop.widget.value);
      }
      await live.close(tester);
    },
  );

  testWidgets('fast-forward termina o pop numérico e as fichas na hora', (
    tester,
  ) async {
    final live = _Live();
    await live.mount(tester);
    final events = fixtureEvents('04-aposta-call-compra');
    await live.replay(
      tester,
      events.take(7).toList(),
    ); // snapshot … seu TurnStarted
    live.events.add(
      events[7],
    ); // BetPlaced (bet do assento 3): fichas voam, pote pop
    await tester.pump(const Duration(milliseconds: 120));
    final overlay = tester.state<FxOverlayState>(find.byType(FxOverlay));
    expect(overlay.flyingChips, greaterThan(0));
    live.fx(tester).queue.fastForward();
    await tester.pump();
    expect(overlay.flyingChips, 0);
    for (final pop in tester.stateList<PopDigitsState>(
      find.byType(PopDigits),
    )) {
      expect(pop.shown, pop.widget.value);
    }
    await live.close(tester);
  });

  testWidgets('TableSnapshot limpa a fila e renderiza sem animar', (
    tester,
  ) async {
    final live = _Live();
    await live.mount(tester);
    final events = fixtureEvents('03-showdown-sem-apostas');
    // snapshot + entrada na mesa + início da mão, sem dar tempo à fila
    for (final e in events.take(8)) {
      live.events.add(e);
    }
    final fx = live.fx(tester);
    expect(fx.queue.pendingCount, greaterThan(0));
    final before = live.sfx.played.length;
    live.events.add(events.first); // Resync → TableSnapshot
    expect(fx.queue.pendingCount, 0);
    await tester.pump(const Duration(seconds: 3));
    expect(live.sfx.played.length, before); // o que estava na fila não toca
    expect(find.byType(LimitRoll), findsOneWidget);
    expect(
      tester.state<LimitRollState>(find.byType(LimitRoll)).rolling,
      isFalse,
    );
    await live.close(tester);
  });

  testWidgets('"Vibração" desligada: nenhum haptic; o som continua', (
    tester,
  ) async {
    final live = _Live();
    await live.mount(tester);
    live.events.add(fixtureEvents('03-showdown-sem-apostas').first);
    await tester.pump();
    live
        .container(tester)
        .read(juiceSettingsProvider.notifier)
        .setVibration(false);
    await tester.pump();
    await live.replay(
      tester,
      fixtureEvents('03-showdown-sem-apostas').skip(1).toList(),
    );
    expect(live.haptics.fired, isEmpty);
    expect(live.sfx.sounds, isNotEmpty);
    await live.close(tester);
  });

  testWidgets('"Som" desligado: nenhum SFX; os haptics continuam', (
    tester,
  ) async {
    final live = _Live();
    await live.mount(tester);
    live.events.add(fixtureEvents('03-showdown-sem-apostas').first);
    await tester.pump();
    live.container(tester).read(juiceSettingsProvider.notifier).setSound(false);
    await tester.pump();
    await live.replay(
      tester,
      fixtureEvents('03-showdown-sem-apostas').skip(1).toList(),
    );
    expect(live.sfx.played, isEmpty);
    expect(live.haptics.fired, isNotEmpty);
    await live.close(tester);
  });

  group('"Reduzir movimento"', () {
    /// Maior deslocamento do shake depois do all-in da fixture 10, amostrado a cada frame.
    Future<double> maxShake(WidgetTester tester, {required bool reduce}) async {
      final live = _Live();
      await live.mount(tester);
      final events = fixtureEvents('10-side-pot-um-allin');
      live.events.add(events.first);
      await tester.pump();
      live
          .container(tester)
          .read(juiceSettingsProvider.notifier)
          .setReduceMotion(reduce);
      await tester.pump();
      var max = 0.0;
      void sample() =>
          max = math.max(max, live.fx(tester).controller.shake.value.distance);
      live.fx(tester).controller.shake.addListener(sample);
      for (final e in events.skip(1)) {
        live.events.add(e);
        for (var i = 0; i < 40; i++) {
          await tester.pump(const Duration(milliseconds: 16));
        }
      }
      // a mesa inteira vê o ajuste (cartas: idle e tilt; feltro: uTime)
      final card = find.byType(CardWidget);
      if (card.evaluate().isNotEmpty) {
        expect(
          MediaQuery.disableAnimationsOf(tester.element(card.first)),
          reduce,
        );
      }
      await live.close(tester);
      return max;
    }

    testWidgets('desligado: o all-in sacode a mesa', (tester) async {
      expect(await maxShake(tester, reduce: false), greaterThan(0));
    });

    testWidgets('ligado: sem shake, e a mesa recebe disableAnimations', (
      tester,
    ) async {
      expect(await maxShake(tester, reduce: true), 0);
    });

    testWidgets('ligado: o limite aparece sem sorteio', (tester) async {
      final live = _Live();
      await live.mount(tester);
      final events = fixtureEvents('03-showdown-sem-apostas');
      live.events.add(events.first);
      await tester.pump();
      live
          .container(tester)
          .read(juiceSettingsProvider.notifier)
          .setReduceMotion(true);
      await tester.pump();
      final roll = events.indexWhere((e) => e.type == 'LimitRolled');
      await live.replay(
        tester,
        events.sublist(1, roll + 1),
        gap: const Duration(milliseconds: 400),
      );
      await tester.pump(const Duration(milliseconds: 100));
      expect(
        tester.state<LimitRollState>(find.byType(LimitRoll)).rolling,
        isFalse,
      );
      await live.close(tester);
    });
  });

  testWidgets(
    'sorteio do limite: cicla 5–12 por 600 ms e para no valor do evento',
    (tester) async {
      final live = _Live();
      await live.mount(tester);
      final events = fixtureEvents('03-showdown-sem-apostas');
      final roll = events.indexWhere((e) => e.type == 'LimitRolled');
      await live.replay(
        tester,
        events.sublist(0, roll + 1),
        gap: const Duration(milliseconds: 400),
      );
      // a batida do limite sai da fila depois das anteriores
      final state = tester.state<LimitRollState>(find.byType(LimitRoll));
      var sawRoll = false;
      for (var i = 0; i < 40 && !sawRoll; i++) {
        await tester.pump(const Duration(milliseconds: 25));
        sawRoll = state.rolling;
      }
      expect(sawRoll, isTrue);
      await tester.pump(const Duration(milliseconds: 700));
      expect(state.rolling, isFalse);
      final limit = (events[roll].payload as LimitRolledPayload).limit;
      expect(find.bySemanticsLabel('limite $limit'), findsOneWidget);
      await live.close(tester);
    },
  );

  testWidgets(
    '3, 2, 1 s do seu turno: sfx_tick (1,0 → 1,12 → 1,25) + mediumImpact',
    (tester) async {
      final live = _Live();
      await live.mount(tester);
      final events = fixtureEvents('04-aposta-call-compra');
      await live.replay(tester, events.take(6).toList());
      live.sfx.played.clear();
      live.haptics.fired.clear();
      final turn = events[6]; // TurnStarted do assento 3 (você)
      final p = turn.payload as TurnStartedPayload;
      expect(p.seat, 3);
      final left = p.deadline - kFixtureNow;
      expect(left, greaterThan(3000));
      live.events.add(turn);
      await tester.pump();
      expect(live.sfx.sounds, <Sfx>[Sfx.turn]);
      await tester.pump(Duration(milliseconds: left - 3000 - 10));
      expect(live.sfx.sounds.where((s) => s == Sfx.tick), isEmpty);
      await tester.pump(const Duration(milliseconds: 3000));
      final ticks = <double>[
        for (final x in live.sfx.played)
          if (x.sfx == Sfx.tick) x.rate,
      ];
      expect(ticks, kTickPitches);
      expect(
        live.haptics.fired.where((h) => h == HapticKind.medium),
        hasLength(4), // começo do turno + 3 segundos
      );
      await live.close(tester);
    },
  );

  testWidgets('turno alheio: sem tick nem som de turno', (tester) async {
    final live = _Live();
    await live.mount(tester);
    final events = fixtureEvents('04-aposta-call-compra');
    await live.replay(tester, events.take(8).toList()); // até o seu bet
    live.sfx.played.clear();
    live.events.add(events[8]); // TurnStarted do assento 0
    expect((events[8].payload as TurnStartedPayload).seat, isNot(3));
    await tester.pump(const Duration(seconds: 30));
    expect(live.sfx.sounds, isNot(contains(Sfx.turn)));
    expect(live.sfx.sounds, isNot(contains(Sfx.tick)));
    await live.close(tester);
  });

  testWidgets('barra superior: som liga/desliga; ajustes abrem o sheet', (
    tester,
  ) async {
    final live = _Live();
    await live.mount(tester);
    live.events.add(fixtureEvents('03-showdown-sem-apostas').first);
    await tester.pump();
    final c = live.container(tester);
    expect(find.byKey(const Key('icon-sound_on')), findsOneWidget);

    await tester.tap(find.byKey(SettingsKeys.soundToggle));
    await tester.pump();
    expect(c.read(juiceSettingsProvider).sound, isFalse);
    expect(find.byKey(const Key('icon-sound_off')), findsOneWidget);
    await tester.tap(find.byKey(SettingsKeys.soundToggle));
    await tester.pump();
    expect(c.read(juiceSettingsProvider).sound, isTrue);

    live.sfx.played.clear();
    await tester.tap(find.byKey(SettingsKeys.open));
    await tester.pump();
    expect(find.byKey(SettingsKeys.sheet), findsOneWidget);
    expect(live.sfx.sounds, <Sfx>[Sfx.ui]); // botão de UI fora da jogada

    await tester.tap(find.byKey(SettingsKeys.vibration));
    await tester.pump();
    expect(c.read(juiceSettingsProvider).vibration, isFalse);
    expect(find.text('VIBRAÇÃO: DESLIGADO'), findsOneWidget);

    expect(find.text('REDUZIR MOVIMENTO: DESLIGADO'), findsOneWidget);
    await tester.tap(find.byKey(SettingsKeys.reduceMotion));
    await tester.pump();
    expect(c.read(juiceSettingsProvider).reduceMotion, isTrue);
    expect(
      MediaQuery.disableAnimationsOf(
        tester.element(find.byType(PopDigits).first),
      ),
      isTrue,
    );

    await tester.tap(find.byKey(SettingsKeys.sound));
    await tester.pump();
    expect(c.read(juiceSettingsProvider).sound, isFalse);

    await tester.tap(find.byKey(SettingsKeys.close));
    await tester.pump();
    expect(find.byKey(SettingsKeys.sheet), findsNothing);
    await live.close(tester);
  });

  group('haptic de UI (selectionClick)', () {
    Widget scoped(FxController c, Widget child) => Directionality(
      textDirection: TextDirection.ltr,
      child: MediaQuery(
        data: const MediaQueryData(size: Size(360, 640)),
        child: PixelGrid(
          child: FxScope(controller: c, child: child),
        ),
      ),
    );

    FxController controller(RecordingHaptics h) => FxController(
      sfx: SfxService(backend: RecordingSfxBackend()),
      haptics: Haptics(h),
    );

    testWidgets('toque em botão', (tester) async {
      final h = RecordingHaptics();
      var taps = 0;
      await tester.pumpWidget(
        scoped(
          controller(h),
          Center(
            child: ActionButton(
              label: 'PUXAR',
              icon: 'hit',
              onTap: () => taps++,
            ),
          ),
        ),
      );
      await tester.tap(find.byType(ActionButton));
      expect(taps, 1);
      expect(h.fired, <HapticKind>[HapticKind.selection]);
    });

    testWidgets('slider: a cada 10% do range', (tester) async {
      final h = RecordingHaptics();
      late BuildContext ctx;
      await tester.pumpWidget(
        scoped(
          controller(h),
          Builder(
            builder: (c) {
              ctx = c;
              return const SizedBox();
            },
          ),
        ),
      );
      sliderStepHaptic(ctx, 10, 15, 0, 100); // mesmo décimo
      expect(h.fired, isEmpty);
      sliderStepHaptic(ctx, 15, 21, 0, 100); // cruzou 20%
      expect(h.fired, <HapticKind>[HapticKind.selection]);
      sliderStepHaptic(ctx, 100, 0, 0, 100);
      expect(h.fired, hasLength(2));
    });

    testWidgets('"Vibração" desligada: nem o toque vibra', (tester) async {
      final h = RecordingHaptics();
      final c = controller(h)..haptics.enabled = false;
      await tester.pumpWidget(
        scoped(
          c,
          Center(
            child: ActionButton(label: 'PARAR', onTap: () {}),
          ),
        ),
      );
      await tester.tap(find.byType(ActionButton));
      expect(h.fired, isEmpty);
    });
  });

  testWidgets('estouro: dois heavyImpact com 90 ms', (tester) async {
    final h = RecordingHaptics();
    final haptics = Haptics(h)..play(HapticKind.bust);
    expect(h.fired, <HapticKind>[HapticKind.heavy]);
    await tester.pump(const Duration(milliseconds: 89));
    expect(h.fired, hasLength(1));
    await tester.pump(const Duration(milliseconds: 1));
    expect(h.fired, <HapticKind>[HapticKind.heavy, HapticKind.heavy]);
    haptics.dispose();
  });

  group('pop numérico', () {
    Widget host(int value, {bool reduce = false, FxController? c}) =>
        Directionality(
          textDirection: TextDirection.ltr,
          child: MediaQuery(
            data: MediaQueryData(
              size: const Size(360, 640),
              disableAnimations: reduce,
            ),
            child: PixelGrid(
              child: c == null
                  ? PopDigits(value, color: const Color(0xFFFFFFFF))
                  : FxScope(
                      controller: c,
                      child: PopDigits(value, color: const Color(0xFFFFFFFF)),
                    ),
            ),
          ),
        );

    testWidgets('conta do valor antigo ao novo em 450 ms e cresce com a mola', (
      tester,
    ) async {
      await tester.pumpWidget(host(100));
      final s = tester.state<PopDigitsState>(find.byType(PopDigits));
      expect(s.shown, 100); // a primeira construção não anima
      await tester.pumpWidget(host(200));
      await tester.pump(const Duration(milliseconds: 100));
      expect(s.shown, inExclusiveRange(100, 200));
      expect(find.byType(Transform), findsOneWidget); // escala da mola
      await tester.pump(const Duration(milliseconds: 400));
      expect(s.shown, 200);
      await tester.pumpAndSettle();
      expect(find.byType(Transform), findsNothing);
    });

    testWidgets('pico da mola ≈ 1,18', (tester) async {
      expect(PopMotion.kickVelocity, greaterThan(0));
      await tester.pumpWidget(host(1));
      await tester.pumpWidget(host(2));
      var peak = 1.0;
      for (var i = 0; i < 30; i++) {
        await tester.pump(const Duration(milliseconds: 4));
        final t = find.byType(Transform);
        if (t.evaluate().isEmpty) continue;
        final m = tester.widget<Transform>(t).transform;
        peak = math.max(peak, m.getMaxScaleOnAxis());
      }
      expect(peak, closeTo(1.18, 0.01));
    });

    testWidgets('"Reduzir movimento": sem escala, 150 ms', (tester) async {
      await tester.pumpWidget(host(100, reduce: true));
      final s = tester.state<PopDigitsState>(find.byType(PopDigits));
      await tester.pumpWidget(host(200, reduce: true));
      await tester.pump(const Duration(milliseconds: 16));
      expect(find.byType(Transform), findsNothing);
      await tester.pump(const Duration(milliseconds: 150));
      expect(s.shown, 200);
    });

    testWidgets('flush da fila (fast-forward/snapshot) termina na hora', (
      tester,
    ) async {
      final c = FxController(
        sfx: SfxService(backend: RecordingSfxBackend()),
        haptics: Haptics(RecordingHaptics()),
      );
      await tester.pumpWidget(host(100, c: c));
      final s = tester.state<PopDigitsState>(find.byType(PopDigits));
      await tester.pumpWidget(host(900, c: c));
      await tester.pump(const Duration(milliseconds: 50));
      expect(s.shown, lessThan(900));
      c.flushes.value++;
      await tester.pump();
      expect(s.shown, 900);
      expect(find.byType(Transform), findsNothing);
    });
  });
}
