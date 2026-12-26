/// MOB-09 e MOB-11: as travas da sessão e do vídeo, sem depender da tela.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/core/ads/admob_gateway.dart';
import 'package:limiar/core/ads/rewarded_factory.dart';
import 'package:limiar/core/ads/consent.dart';
import 'package:limiar/core/ads/rewarded_service.dart';
import 'package:limiar/core/auth/account_api.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/auth_tokens.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/auth/store_platform.dart';

import '../../support/account_fakes.dart';
import '../../support/ads_fakes.dart';
import '../../support/auth_fakes.dart';

final DateTime _t0 = DateTime.utc(2026, 12, 25, 12);

void main() {
  late FakeAuthApi api;
  late FakeAccountApi accounts;
  late FakeStorePlatform shop;
  late MemoryTokenStore store;
  var open = true;

  setUp(() {
    api = FakeAuthApi();
    accounts = FakeAccountApi();
    shop = FakeStorePlatform();
    store = MemoryTokenStore();
    open = true;
  });

  AuthSession session({bool withShop = false}) => AuthSession(
    api: api,
    store: store,
    platform: 'android',
    appVersion: '1',
    now: () => _t0,
    storePlatform: withShop ? shop : null,
    accountApi: accounts,
    isOpen: () => open,
  );

  AuthTokens stored({bool expired = false}) => fakeTokens(
    100,
    expiresAt: _t0.millisecondsSinceEpoch + (expired ? 0 : 600000),
  );

  final locked = throwsA(isA<SessionLockedException>());

  test(
    'MOB-09: travada, não lê o cofre, não pede e não entrega nada',
    () async {
      open = false;
      for (final tokens in <AuthTokens?>[
        null,
        stored(),
        stored(expired: true),
      ]) {
        store = MemoryTokenStore(tokens: tokens);
        final s = session(withShop: true);
        await expectLater(s.accessToken(), locked);
        await expectLater(s.withSession('user-1', (_, __) async => 1), locked);
        await expectLater(s.deleteAccount('user-1'), locked);
        expect(store.log, isEmpty);
      }
      expect(api.calls, isEmpty);
      expect(accounts.calls, isEmpty);
      expect(shop.calls, isEmpty);
    },
  );

  test('MOB-12: o código sai do cofre com a sessão travada', () async {
    open = false;
    expect(await session().storedAccountCode(), isNull);
    store.tokens = stored();
    expect(await session().storedAccountCode(), 'user-1');
    store.failReads = 1;
    expect(await session().storedAccountCode(), isNull);
    expect(api.calls, isEmpty);
  });

  test('MOB-11: conta criada em voo é gravada e não entrega token', () async {
    api.hold = Completer<void>();
    final s = session();
    final asked = expectLater(s.accessToken(), locked);
    await pumpEventQueue();
    expect(api.guestCalls, 1);
    open = false;
    api.hold!.complete();
    await asked;
    expect(store.tokens!.refreshToken, 'refresh-1');

    open = true; // a loja corrigiu: a mesma conta volta
    expect(await s.accessToken(), 'access-1');
    expect(api.guestCalls, 1);
  });

  test('MOB-11: renovação em voo é gravada e não entrega token', () async {
    store.tokens = stored(expired: true);
    api.hold = Completer<void>();
    final s = session();
    final asked = expectLater(s.accessToken(), locked);
    await pumpEventQueue();
    open = false;
    api.hold!.complete();
    await asked;
    expect(api.calls, <String>['refresh:refresh-100']);
    expect(store.tokens!.refreshToken, 'refresh-1');
  });

  test('MOB-11: troca em voo é gravada', () async {
    store.tokens = stored();
    final s = session();
    final reply = Completer<AuthTokens>();
    final done = s.switchTo('user-1', (_, __) => reply.future);
    await pumpEventQueue();
    open = false;
    reply.complete(fakeTokens(60, userId: 'user-saved'));
    await done;
    expect(store.tokens!.userId, 'user-saved');
    await expectLater(s.accessToken(), locked);
  });

  test('MOB-11: exclusão em voo termina', () async {
    store.tokens = stored();
    accounts.holdDelete = Completer<void>();
    final s = session();
    final done = s.deleteAccount('user-1');
    await pumpEventQueue();
    open = false;
    accounts.holdDelete!.complete();
    await done;
    expect(s.status, AuthStatus.deleted);
    expect(store.tokens, isNull);
  });

  test(
    'MOB-11: trava entre a loja e o servidor: nenhuma conta nasce',
    () async {
      final s = AuthSession(
        api: api,
        store: store,
        platform: 'android',
        appVersion: '1',
        storePlatform: _SlowShop(() => open = false),
        accountApi: accounts,
        isOpen: () => open,
      );
      await expectLater(s.accessToken(), locked);
      expect(api.calls, isEmpty);
      expect(accounts.calls, isEmpty);
    },
  );

  AuthSession withStore(StorePlatform platform, AccountApi api2) => AuthSession(
    api: api,
    store: store,
    platform: 'android',
    appVersion: '1',
    now: () => _t0,
    storePlatform: platform,
    accountApi: api2,
    isOpen: () => open,
  );

  test(
    'SEC-R254-01 (b): a loja demora, a trava fecha e ela recusa: sem guest',
    () async {
      final s = withStore(_DecliningShop(() => open = false), accounts);
      await expectLater(s.accessToken(), locked);
      expect(api.guestCalls, 0);
      expect(store.tokens, isNull);
    },
  );

  test(
    'SEC-R254-01 (c): conta da loja em voo é gravada e não entrega token',
    () async {
      final reply = Completer<void>();
      final slow = _SlowStoreApi(reply.future);
      final s = withStore(shop, slow);
      final asked = expectLater(s.accessToken(), locked);
      await pumpEventQueue();
      expect(slow.calls, hasLength(1));
      open = false;
      reply.complete();
      await asked;
      expect(store.tokens!.userId, 'user-saved');
      expect(api.calls, isEmpty);
    },
  );

  test(
    'SEC-R254-01 (d): 401 e renovação em voo: grava e não reenvia o pedido',
    () async {
      store.tokens = stored();
      api.hold = Completer<void>();
      var sent = 0;
      final asked = expectLater(
        session().withSession<void>('user-1', (_, __) async {
          sent++;
          throw const AccountException(AccountFailure.accessRejected);
        }),
        locked,
      );
      await pumpEventQueue();
      expect(api.calls, <String>['refresh:refresh-100']);
      open = false;
      api.hold!.complete();
      await asked;
      expect(sent, 1);
      expect(store.tokens!.refreshToken, 'refresh-1');
    },
  );

  test('401 no pedido da conta com a trava: nem renova nem repete', () async {
    store.tokens = stored();
    var sent = 0;
    await expectLater(
      session().withSession<void>('user-1', (_, __) async {
        sent++;
        open = false;
        throw const AccountException(AccountFailure.accessRejected);
      }),
      locked,
    );
    expect(sent, 1);
    expect(api.calls, isEmpty);
  });

  group('MOB-11: o vídeo confere a trava a cada passo', () {
    late FakeAdsApi ads;
    late FakeAdGateway gateway;
    late FakeConsentGateway consent;

    /// A trava fecha na [closeAt]ª consulta (1 = a primeira).
    Future<RewardedOutcome> watch(int closeAt) {
      ads = FakeAdsApi();
      gateway = FakeAdGateway();
      consent = FakeConsentGateway();
      var asked = 0;
      return RewardedService(
        api: ads,
        gateway: gateway,
        consent: consent,
        userId: () async => 'user-1',
        adUnitId: () => 'bloco',
        isOpen: () => ++asked < closeAt,
      ).watch();
    }

    test('antes do consentimento, da sessão e do anúncio', () async {
      for (final (closeAt, consents, sessions) in <(int, int, int)>[
        (1, 0, 0),
        (2, 1, 0),
        (3, 1, 1),
      ]) {
        expect(await watch(closeAt), isA<RewardedUnavailable>());
        expect(consent.gatherCalls, consents, reason: 'passo $closeAt');
        expect(ads.openCalls, sessions, reason: 'passo $closeAt');
        expect(gateway.calls, isEmpty, reason: 'passo $closeAt');
      }
      expect(await watch(4), isA<RewardedCompleted>());
    });

    test(
      'MOB-09: travado, nem as opções de privacidade falam com o UMP',
      () async {
        final service = RewardedService(
          api: FakeAdsApi(),
          gateway: FakeAdGateway(),
          consent: consent = FakeConsentGateway()..optionsRequired = true,
          userId: () async => 'user-1',
          adUnitId: () => 'bloco',
          isOpen: () => false,
        );
        expect(await service.privacyOptionsRequired(), isFalse);
        await service.showPrivacyOptions();
        expect(consent.optionsShown, 0);
      },
    );

    group('SEC-R254-01 (a): a fábrica repassa a trava', () {
      late List<String> sent;
      late List<String> ump;

      setUp(() {
        TestWidgetsFlutterBinding.ensureInitialized();
        sent = <String>[];
        ump = <String>[];
        final messenger =
            TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
        void record(String channel, List<String> into) {
          messenger.setMockMessageHandler(channel, (message) async {
            into.add(_ascii(message!));
            return const StandardMethodCodec().encodeSuccessEnvelope(null);
          });
          addTearDown(() => messenger.setMockMessageHandler(channel, null));
        }

        record('plugins.flutter.io/google_mobile_ads', sent);
        record('plugins.flutter.io/google_mobile_ads/ump', ump);
      });

      RewardedService make(
        bool Function() isOpen, {
        RewardedAdGateway? gateway,
        AdConsentGateway? consent,
      }) {
        store.tokens = stored();
        final s = session();
        final rest = FakeRestClient()
          ..script.add(
            const RestResponse(200, <String, Object?>{
              'nonce': 'n',
              'slot': 1,
              'expiresAt': 1,
            }),
          );
        return createRewardedService(
          client: AuthedRestClient(rest: rest, session: s),
          session: s,
          flavor: Flavor.staging,
          isIos: false,
          gateway: gateway,
          consent: consent,
          isOpen: isOpen,
        );
      }

      test('ao serviço', () async {
        gateway = FakeAdGateway();
        consent = FakeConsentGateway();
        final service = make(() => false, gateway: gateway, consent: consent);
        expect(await service.watch(), isA<RewardedUnavailable>());
        expect(consent.gatherCalls, 0);
        expect(gateway.calls, isEmpty);
      });

      test('ao gateway do AdMob', () async {
        // as três consultas do serviço passam; a 4ª é a primeira do gateway
        var asked = 0;
        final service = make(() => ++asked < 4, consent: FakeConsentGateway());
        expect(await service.watch(), isA<RewardedUnavailable>());
        expect(asked, 4);
        expect(sent, isEmpty);
      });

      test('ao gateway do UMP', () async {
        // a 1ª consulta é a do serviço; a 2ª, a do UMP depois da atualização
        var asked = 0;
        final service = make(() => ++asked < 2, gateway: FakeAdGateway());
        expect(await service.watch(), isA<RewardedUnavailable>());
        expect(
          ump.where((m) => m.contains('requestConsentInfoUpdate')),
          hasLength(1),
        );
        expect(ump.where((m) => m.contains('loadAndShow')), isEmpty);
      });

      test('trava durante a configuração: o SDK nem inicia', () async {
        final result =
            await AdMobRewardedGateway(
              maxAdContentRating: 'T',
              applyConfiguration: (_) async => open = false,
              isOpen: () => open,
            ).loadAndShow(
              adUnitId: 'bloco',
              userId: 'u',
              customData: 'n',
              personalized: false,
            );
        expect(result, isA<AdRunFailed>());
        expect(sent.where((m) => m.contains('initialize')), isEmpty);
        expect(sent.where((m) => m.contains('loadRewardedAd')), isEmpty);
      });

      test('trava durante o início do SDK: nada é carregado', () async {
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
            .setMockMessageHandler('plugins.flutter.io/google_mobile_ads', (
              message,
            ) async {
              sent.add(_ascii(message!));
              if (sent.last.contains('initialize')) open = false;
              return const StandardMethodCodec().encodeSuccessEnvelope(null);
            });
        final result =
            AdMobRewardedGateway(
              maxAdContentRating: 'T',
              isOpen: () => open,
            ).loadAndShow(
              adUnitId: 'bloco',
              userId: 'u',
              customData: 'n',
              personalized: false,
            );
        expect(
          await result.timeout(const Duration(seconds: 2)),
          isA<AdRunFailed>(),
        );
        expect(sent.where((m) => m.contains('initialize')), hasLength(1));
        expect(sent.where((m) => m.contains('loadRewardedAd')), isEmpty);
      });
    });

    test('antes de carregar e antes de mostrar', () async {
      TestWidgetsFlutterBinding.ensureInitialized();
      debugDefaultTargetPlatformOverride = TargetPlatform.android;
      addTearDown(() => debugDefaultTargetPlatformOverride = null);
      const name = 'plugins.flutter.io/google_mobile_ads';
      const codec = StandardMethodCodec();
      final messenger =
          TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
      final sent = <String>[];
      messenger.setMockMessageHandler(name, (message) async {
        sent.add(_ascii(message!));
        return codec.encodeSuccessEnvelope(null);
      });
      addTearDown(() => messenger.setMockMessageHandler(name, null));
      int count(String method) => sent.where((m) => m.contains(method)).length;
      Future<AdRunResult> run() =>
          AdMobRewardedGateway(
            maxAdContentRating: 'T',
            isOpen: () => open,
          ).loadAndShow(
            adUnitId: 'bloco',
            userId: 'u',
            customData: 'n',
            personalized: false,
          );

      open = false;
      expect(await run(), isA<AdRunFailed>());
      expect(sent, isEmpty);

      /// Carrega e, com o anúncio pronto, deixa a trava em [stayOpen].
      Future<void> load({required bool stayOpen}) async {
        sent.clear();
        open = true;
        final result = run();
        for (var i = 0; i < 200 && count('loadRewardedAd') == 0; i++) {
          await Future<void>.delayed(const Duration(milliseconds: 5));
        }
        expect(count('loadRewardedAd'), 1);
        open = stayOpen;
        for (var id = 0; id < 5; id++) {
          await messenger.handlePlatformMessage(
            name,
            codec.encodeMethodCall(
              MethodCall('onAdEvent', <String, Object?>{
                'adId': id,
                'eventName': 'onAdLoaded',
              }),
            ),
            (_) {},
          );
        }
        if (stayOpen) {
          await pumpEventQueue();
          unawaited(result);
        } else {
          expect(await result, isA<AdRunFailed>());
        }
      }

      await load(stayOpen: false);
      expect(count('showAdWithoutView'), 0);
      expect(count('disposeAd'), 1);
      // controle: sem a trava, o mesmo caminho mostra o anúncio
      await load(stayOpen: true);
      expect(count('showAdWithoutView'), 1);
    });
  });
}

String _ascii(ByteData message) => String.fromCharCodes(
  message.buffer.asUint8List(message.offsetInBytes, message.lengthInBytes),
);

class _DecliningShop extends FakeStorePlatform {
  _DecliningShop(this.beforeAnswer) : super(entry: StoreEntry.declined);

  final void Function() beforeAnswer;

  @override
  Future<StoreEntry> signedIn() async {
    await pumpEventQueue();
    beforeAnswer();
    return super.signedIn();
  }
}

class _SlowStoreApi extends FakeAccountApi {
  _SlowStoreApi(this.reply);

  final Future<void> reply;

  @override
  Future<StoreSession> storeSignIn({
    required StoreProvider provider,
    required String deviceId,
    required String platform,
    required String appVersion,
    required Map<String, Object> proof,
  }) async {
    final session = await super.storeSignIn(
      provider: provider,
      deviceId: deviceId,
      platform: platform,
      appVersion: appVersion,
      proof: proof,
    );
    await reply;
    return session;
  }
}

class _SlowShop extends FakeStorePlatform {
  _SlowShop(this.onProof);

  final void Function() onProof;

  @override
  Future<Map<String, Object>?> proof() async {
    onProof();
    return super.proof();
  }
}
