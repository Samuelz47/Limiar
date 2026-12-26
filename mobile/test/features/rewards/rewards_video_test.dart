/// Vídeo recompensado na tela de Recompensas (M4-T8, MOB-06): o app mostra o anúncio e depois
/// **consulta** o servidor; o saldo só muda quando `GET /rewards/status` o devolve.
library;

import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/ads/ads_api.dart';
import 'package:limiar/core/ads/consent.dart';
import 'package:limiar/core/ads/rewarded_service.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/rewards/rewards_api.dart'
    show RewardsFormatException;
import 'package:limiar/features/rewards/rewards_controller.dart';
import 'package:limiar/features/rewards/rewards_screen.dart';
import 'package:limiar/features/table/fx/haptics.dart';

import '../../support/ads_fakes.dart';
import '../../support/fx_fakes.dart';
import '../../support/rewards_fakes.dart';
import '../../support/table_harness.dart';

void main() {
  setUpAll(loadAppFonts);

  late FakeRewardsApi api;
  late FakeAdsApi adsApi;
  late FakeAdGateway gateway;
  late RecordingSfxBackend sfxBackend;
  late RecordingHaptics hapticSink;
  late int localNow;
  late List<Duration> delays;
  late List<int?> balanceAtDelay;
  late RewardsController controller;

  RewardsController build({RewardedService? rewarded, bool service = true}) {
    return RewardsController(
      api: api,
      clock: ServerClock(localNow: () => localNow),
      sfx: SfxService(backend: sfxBackend),
      haptics: Haptics(hapticSink),
      rewarded: service ? (rewarded ?? fakeRewarded(adsApi, gateway)) : null,
      delay: (d) async {
        delays.add(d);
        balanceAtDelay.add(controller.balance);
      },
    );
  }

  setUp(() {
    api = FakeRewardsApi();
    adsApi = FakeAdsApi();
    gateway = FakeAdGateway();
    sfxBackend = RecordingSfxBackend();
    hapticSink = RecordingHaptics();
    localNow = kRewardsResetMs - const Duration(hours: 5).inMilliseconds;
    delays = <Duration>[];
    balanceAtDelay = <int?>[];
    controller = build();
  });

  tearDown(() => controller.dispose());

  group('MOB-06: o crédito vem só do servidor', () {
    test(
      'onUserEarnedReward não muda o saldo; só o status do servidor muda',
      () async {
        api.statuses.add(status(adsUsed: 1, balance: 3150));
        await controller.load();
        int? balanceWhenEarned;
        gateway.onEarned = () => balanceWhenEarned = controller.balance;
        // 1ª consulta: o SSV ainda não chegou (nada mudou); 2ª: o servidor já creditou
        api.statuses
          ..clear()
          ..addAll(<Object>[
            status(adsUsed: 1, balance: 3150),
            status(adsUsed: 2, balance: 3450),
          ]);

        await controller.watchVideo();

        expect(
          balanceWhenEarned,
          3150,
          reason: 'o callback do SDK não credita',
        );
        expect(balanceAtDelay, <int?>[
          3150,
        ], reason: 'segue 3150 até o servidor confirmar');
        expect(
          controller.balance,
          3450,
          reason: 'o saldo é o que o status devolveu',
        );
        expect(controller.status!.ads.usedToday, 2);
        expect(controller.notice, 'Vídeo confirmado: +300 fichas.');
        expect(controller.video, VideoPhase.idle);
        expect(
          api.claimCalls,
          0,
          reason: 'o app nunca credita nem resgata por conta própria',
        );
        expect(sfxBackend.sounds, <Sfx>[Sfx.purchase]);
        expect(hapticSink.fired, <HapticKind>[HapticKind.medium]);
      },
    );

    test('o saldo mostrado nunca é somado no cliente', () async {
      api.statuses.add(status(adsUsed: 0, balance: 1000));
      await controller.load();
      // o servidor creditou 300 mas devolve o saldo que quiser (ex.: outra compra no meio)
      api.statuses
        ..clear()
        ..add(status(adsUsed: 1, balance: 1234));
      await controller.watchVideo();
      expect(controller.balance, 1234);
    });

    test('a consulta é de 1 s em 1 s, até 10 vezes; sem crédito: recompensa pendente', () async {
      api.statuses.add(status(adsUsed: 1));
      await controller.load();
      api.statusCalls = 0;
      await controller.watchVideo();
      expect(api.statusCalls, kVideoPollAttempts);
      expect(delays, everyElement(const Duration(seconds: 1)));
      expect(delays.length, kVideoPollAttempts - 1);
      expect(controller.notice, kVideoPending);
      expect(controller.balance, 3150);
      expect(controller.status!.ads.usedToday, 1);
      expect(sfxBackend.played, isEmpty);
      expect(hapticSink.fired, isEmpty);
    });

    test(
      'rede que cai no meio da consulta não aborta: tenta de novo e confirma',
      () async {
        api.statuses.add(status(adsUsed: 1));
        await controller.load();
        api.statuses
          ..clear()
          ..addAll(<Object>[
            const RestNetworkException('timeout'),
            const RewardsFormatException('status 500'),
            status(adsUsed: 2, balance: 3450),
          ]);
        await controller.watchVideo();
        expect(controller.balance, 3450);
        expect(controller.notice, 'Vídeo confirmado: +300 fichas.');
      },
    );

    test(
      'a recompensa pendente aparece quando a tela recarrega o status',
      () async {
        api.statuses.add(status(adsUsed: 1));
        await controller.load();
        await controller.watchVideo();
        expect(controller.notice, kVideoPending);
        api.statuses
          ..clear()
          ..add(status(adsUsed: 2, balance: 3450));
        await controller.load();
        expect(controller.balance, 3450);
        expect(controller.notice, isNull);
      },
    );

    test('descartar o controller no meio da consulta para o laço', () async {
      api.statuses.add(status(adsUsed: 1));
      await controller.load();
      api.statusCalls = 0;
      final done = controller.watchVideo();
      controller.dispose();
      await done;
      expect(api.statusCalls, lessThan(kVideoPollAttempts));
      controller = build(); // o tearDown descarta este
    });
  });

  group('sem crédito, sem consulta', () {
    setUp(() async {
      api.statuses.add(status(adsUsed: 1));
      await controller.load();
      api.statusCalls = 0;
    });

    test('anúncio fechado antes da recompensa: avisa e não consulta', () async {
      gateway.results.add(const AdRunClosedEarly());
      await controller.watchVideo();
      expect(controller.error, kVideoAbandoned);
      expect(api.statusCalls, 0);
      expect(delays, isEmpty);
      expect(controller.video, VideoPhase.idle);
    });

    test('sem resposta ao aviso de privacidade (UMP): avisa e não abre sessão (M4-T28)', () async {
      final consent = FakeConsentGateway(
        state: const AdConsentState(
          canRequestAds: false,
          status: AdConsentStatus.required,
        ),
      );
      controller = build(
        rewarded: fakeRewarded(adsApi, gateway, consent: consent),
      );
      api.statuses.add(status(adsUsed: 0));
      await controller.load();
      await controller.watchVideo();
      expect(controller.error, kVideoConsent);
      expect(adsApi.openCalls, 0);
      expect(gateway.calls, isEmpty);
      expect(controller.video, VideoPhase.idle);
    });

    test('sem anúncio disponível: avisa', () async {
      gateway.results.add(const AdRunFailed(3));
      await controller.watchVideo();
      expect(controller.error, kVideoNoAd);
      expect(api.statusCalls, 0);
    });

    test(
      'recusas do servidor: mensagem de cada uma, anúncio nem carrega',
      () async {
        final cases = <(AdRefusal, String)>[
          (AdRefusal.seated, kVideoSeated),
          (AdRefusal.dailyLimit, kVideoDailyLimit),
          (AdRefusal.cooldown, kVideoCooldown),
          (AdRefusal.rateLimited, kVideoRateLimited),
        ];
        for (final (reason, message) in cases) {
          adsApi.sessions.add(AdSessionRefused(reason));
          await controller.watchVideo();
          expect(controller.error, message, reason: '$reason');
        }
        expect(gateway.calls, isEmpty);
      },
    );

    test(
      'recusa por intervalo traz o nextAvailableAt do servidor para a tela',
      () async {
        final next = localNow + 30000;
        adsApi.sessions.add(
          AdSessionRefused(AdRefusal.cooldown, nextAvailableAt: next),
        );
        api.statuses
          ..clear()
          ..add(status(adsUsed: 1, nextAvailableAt: next));
        await controller.watchVideo();
        await Future<void>.delayed(Duration.zero);
        expect(controller.nextVideoAt, next);
        expect(controller.untilNextVideo(), const Duration(seconds: 30));
      },
    );

    test('falha de rede ao abrir a sessão', () async {
      adsApi.sessions.add(const AdSessionFailed(networkError: true));
      await controller.watchVideo();
      expect(controller.error, kRewardsNetworkError);
      adsApi.sessions.add(const AdSessionFailed(networkError: false));
      await controller.watchVideo();
      expect(controller.error, kVideoFailed);
    });
  });

  group('guardas', () {
    test('sem serviço no build: não faz nada', () async {
      controller = build(service: false);
      api.statuses.add(status(adsUsed: 1));
      await controller.load();
      expect(controller.videoEnabled, isFalse);
      await controller.watchVideo();
      expect(adsApi.openCalls, 0);
    });

    test('os 3 vídeos do dia já foram: não abre sessão', () async {
      api.statuses.add(status(adsUsed: 3));
      await controller.load();
      await controller.watchVideo();
      expect(adsApi.openCalls, 0);
    });

    test('sem status carregado: não abre sessão', () async {
      await controller.watchVideo();
      expect(adsApi.openCalls, 0);
    });

    test('dois toques seguidos abrem uma sessão só', () async {
      api.statuses.add(status(adsUsed: 1));
      await controller.load();
      final first = controller.watchVideo();
      final second = controller.watchVideo();
      await Future.wait(<Future<void>>[first, second]);
      expect(adsApi.openCalls, 1);
    });
  });

  group('tela: os slots de vídeo', () {
    Future<void> show(WidgetTester tester) async {
      useScreen(tester, logical: const Size(360, 640), dpr: 2, textScale: 1);
      await tester.pumpWidget(
        screenHarness(RewardsScreen(controller: controller)),
      );
      await tester.pump();
      await tester.runAsync(() async {
        for (final element in find.byType(Image).evaluate().toList()) {
          await precacheImage((element.widget as Image).image, element);
        }
      });
      await tester.pump(const Duration(milliseconds: 50));
    }

    Future<void> tapSlot(WidgetTester tester, int i) async {
      final finder = find.byKey(Key('slot-$i-watch'));
      await tester.ensureVisible(finder);
      await tester.pump();
      await tester.tap(finder);
    }

    testWidgets('só o próximo slot tem ação; assistido e futuro não', (
      tester,
    ) async {
      api.statuses.add(status(adsUsed: 1));
      await show(tester);
      expect(find.byKey(const Key('slot-0-watch')), findsNothing);
      expect(find.byKey(const Key('slot-1-watch')), findsOneWidget);
      expect(find.byKey(const Key('slot-2-watch')), findsNothing);
      expect(find.text('ASSISTIDO'), findsOneWidget);
      expect(find.text('ASSISTIR +300'), findsNWidgets(2));
    });

    testWidgets('sem serviço (build sem vídeo) nenhum slot tem ação', (
      tester,
    ) async {
      controller.dispose();
      controller = build(service: false);
      api.statuses.add(status(adsUsed: 1));
      await show(tester);
      for (var i = 0; i < 3; i++) {
        expect(find.byKey(Key('slot-$i-watch')), findsNothing);
      }
    });

    testWidgets('tocar assiste, confirma pelo servidor e marca o slot', (
      tester,
    ) async {
      api.statuses.add(status(adsUsed: 1));
      await show(tester);
      api.statuses
        ..clear()
        ..add(status(adsUsed: 2, balance: 3450));
      await tapSlot(tester, 1);
      await tester.pump();
      await tester.pump();
      expect(gateway.calls.single.customData, 'n_test');
      expect(gateway.calls.single.userId, 'user-1');
      expect(find.byKey(const Key('rewards-notice')), findsOneWidget);
      expect(find.text('Vídeo confirmado: +300 fichas.'), findsOneWidget);
      expect(find.text('ASSISTIDO'), findsNWidgets(2));
      expect(find.byKey(const Key('slot-2-watch')), findsOneWidget);
      expect(controller.balance, 3450);
    });

    testWidgets('mostra o estado enquanto abre e enquanto confirma', (
      tester,
    ) async {
      api.statuses.add(status(adsUsed: 1));
      await show(tester);
      gateway.hold = Completer<void>();
      await tapSlot(tester, 1);
      await tester.pump();
      expect(find.text('ABRINDO VÍDEO...'), findsOneWidget);
      expect(
        find.byKey(const Key('slot-1-watch')),
        findsNothing,
        reason: 'sem toque duplo',
      );
      gateway.hold!.complete();
      await tester.pump();
      await tester.pump();
      expect(find.text('ABRINDO VÍDEO...'), findsNothing);
    });

    testWidgets(
      'intervalo do servidor: slot trava com a contagem e libera sozinho',
      (tester) async {
        api.statuses.add(status(adsUsed: 1, nextAvailableAt: localNow + 3000));
        await show(tester);
        expect(find.text('LIBERA EM 00:00:03'), findsOneWidget);
        expect(find.byKey(const Key('slot-1-watch')), findsNothing);
        localNow += 2000;
        await tester.pump(const Duration(seconds: 1));
        expect(find.text('LIBERA EM 00:00:01'), findsOneWidget);
        localNow += 2000;
        await tester.pump(const Duration(seconds: 1));
        expect(find.text('LIBERA EM 00:00:01'), findsNothing);
        expect(find.byKey(const Key('slot-1-watch')), findsOneWidget);
      },
    );

    testWidgets('erro do vídeo aparece no banner', (tester) async {
      api.statuses.add(status(adsUsed: 1));
      await show(tester);
      adsApi.sessions.add(const AdSessionRefused(AdRefusal.seated));
      await tapSlot(tester, 1);
      await tester.pump();
      await tester.pump();
      expect(find.text(kVideoSeated), findsOneWidget);
    });
  });
}
