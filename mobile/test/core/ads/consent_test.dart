/// Consentimento dos anúncios (M4-T28, D-096, P-170; `docs/05` §4.6): a regra do pedido e a ordem
/// dentro do `RewardedService`.
library;

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/ads/ads_api.dart';
import 'package:limiar/core/ads/consent.dart';
import 'package:limiar/core/ads/rewarded_service.dart';

import '../../support/ads_fakes.dart';

AdConsentState _state(bool can, AdConsentStatus status) =>
    AdConsentState(canRequestAds: can, status: status);

void main() {
  group('regra: personalizado só com consentimento dado', () {
    test('obtained + canRequestAds: personalizado', () {
      expect(_state(true, AdConsentStatus.obtained).personalized, isTrue);
    });

    test('sem consentimento dado: nunca personalizado', () {
      for (final status in <AdConsentStatus>[
        AdConsentStatus.notRequired, // região sem formulário (ex.: Brasil): conservador (P-206)
        AdConsentStatus.required,
        AdConsentStatus.unknown,
      ]) {
        expect(_state(true, status).personalized, isFalse, reason: status.name);
      }
    });

    test(
      'canRequestAds falso: nunca personalizado, nem com status obtained',
      () {
        for (final status in AdConsentStatus.values) {
          expect(
            _state(false, status).personalized,
            isFalse,
            reason: status.name,
          );
        }
      },
    );

    test('a falha é fechada: denied não libera pedido nem personaliza', () {
      expect(AdConsentState.denied.canRequestAds, isFalse);
      expect(AdConsentState.denied.personalized, isFalse);
    });
  });

  group(
    'RewardedService: o consentimento vem antes de tudo que fala com o Google',
    () {
      late FakeAdsApi api;
      late FakeAdGateway gateway;
      late List<String> log;

      setUp(() {
        api = FakeAdsApi();
        gateway = FakeAdGateway();
        log = <String>[];
      });

      test(
        'ordem: consentimento → sessão no servidor → load do anúncio',
        () async {
          final consent = FakeConsentGateway()..log = log;
          final spyApi = _LoggingAdsApi(api, log);
          final spyGateway = _LoggingGateway(gateway, log);
          final service = RewardedService(
            api: spyApi,
            gateway: spyGateway,
            consent: consent,
            userId: () async => 'user-1',
            adUnitId: () => 'ca-app-pub-3940256099942544/5224354917',
          );
          expect(await service.watch(), isA<RewardedCompleted>());
          expect(log, <String>['consent', 'session', 'load']);
        },
      );

      test('sem consentimento dado, o pedido sai NÃO personalizado', () async {
        for (final status in <AdConsentStatus>[
          AdConsentStatus.notRequired,
          AdConsentStatus.required,
          AdConsentStatus.unknown,
        ]) {
          gateway.calls.clear();
          final consent = FakeConsentGateway(state: _state(true, status));
          await fakeRewarded(api, gateway, consent: consent).watch();
          expect(
            gateway.calls.single.personalized,
            isFalse,
            reason: status.name,
          );
        }
      });

      test('com consentimento dado, o pedido sai personalizado', () async {
        await fakeRewarded(api, gateway).watch();
        expect(gateway.calls.single.personalized, isTrue);
      });

      test('canRequestAds falso: nenhum pedido, nenhuma sessão, bloco consentRequired', () async {
        final consent = FakeConsentGateway(
          state: _state(false, AdConsentStatus.required),
        );
        final outcome = await fakeRewarded(
          api,
          gateway,
          consent: consent,
        ).watch();
        expect(outcome, isA<RewardedUnavailable>());
        expect(
          (outcome as RewardedUnavailable).block,
          RewardedBlock.consentRequired,
        );
        expect(api.openCalls, 0);
        expect(gateway.calls, isEmpty);
      });

      test('o gateway do UMP lançar é falha fechada, nunca anúncio', () async {
        final consent = FakeConsentGateway()..throwOnGather = true;
        final outcome = await fakeRewarded(
          api,
          gateway,
          consent: consent,
        ).watch();
        expect(
          (outcome as RewardedUnavailable).block,
          RewardedBlock.consentRequired,
        );
        expect(api.openCalls, 0);
        expect(gateway.calls, isEmpty);
      });

      test(
        'sem conta ou sem ID de bloco, o aviso de privacidade nem aparece',
        () async {
          final consent = FakeConsentGateway();
          await fakeRewarded(
            api,
            gateway,
            userId: null,
            consent: consent,
          ).watch();
          await fakeRewarded(
            api,
            gateway,
            adUnit: null,
            consent: consent,
          ).watch();
          expect(consent.gatherCalls, 0);
        },
      );

      test('o estado é lido de novo a cada vídeo (a escolha pode mudar nas opções de privacidade)', () async {
        final consent = FakeConsentGateway();
        final service = fakeRewarded(api, gateway, consent: consent);
        await service.watch();
        consent.state = _state(true, AdConsentStatus.required);
        await service.watch();
        expect(consent.gatherCalls, 2);
        expect(gateway.calls.map((c) => c.personalized), <bool>[true, false]);
      });

      test('a recusa do servidor não muda o consentimento (a sessão vem depois dele)', () async {
        api.sessions.add(const AdSessionRefused(AdRefusal.dailyLimit));
        final consent = FakeConsentGateway();
        final outcome = await fakeRewarded(
          api,
          gateway,
          consent: consent,
        ).watch();
        expect(outcome, isA<RewardedRefused>());
        expect(consent.gatherCalls, 1);
        expect(gateway.calls, isEmpty);
      });

      test('opções de privacidade: o serviço repassa ao UMP (o Perfil mostra o botão, P-208)', () async {
        final consent = FakeConsentGateway()..optionsRequired = true;
        final service = fakeRewarded(api, gateway, consent: consent);
        expect(await service.privacyOptionsRequired(), isTrue);
        await service.showPrivacyOptions();
        expect(consent.optionsShown, 1);
      });
    },
  );
}

/// Registra a chamada da sessão no log compartilhado.
class _LoggingAdsApi implements AdsApi {
  _LoggingAdsApi(this._inner, this._log);
  final FakeAdsApi _inner;
  final List<String> _log;

  @override
  Future<AdSessionResult> openSession() {
    _log.add('session');
    return _inner.openSession();
  }
}

/// Registra o `load` no log compartilhado.
class _LoggingGateway implements RewardedAdGateway {
  _LoggingGateway(this._inner, this._log);
  final FakeAdGateway _inner;
  final List<String> _log;

  @override
  Future<AdRunResult> loadAndShow({
    required String adUnitId,
    required String userId,
    required String customData,
    required bool personalized,
  }) {
    _log.add('load');
    return _inner.loadAndShow(
      adUnitId: adUnitId,
      userId: userId,
      customData: customData,
      personalized: personalized,
    );
  }
}
