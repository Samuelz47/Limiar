/// Revisão do Security do #142 (consentimento no Perfil e `AuthException` na loja e nas
/// Recompensas), pós-merge (D-107): `docs/reviews/m4-141-142-security-review.md`.
///
/// - **SEC-R142-01** e **SEC-R142-02** (corrigidos na D-110, P-248 e P-249): os testes com esses
///   nomes provam a correção.
/// - Os demais são propriedades que o #142 tem de manter. O UMP aqui é o código Dart real do plugin
///   sobre um canal simulado que responde **depois** (o SDK de verdade é assíncrono), sem importar o
///   SDK de anúncios (guarda `tools/check_ads_formats.sh --source`).
library;

import 'dart:async';
import 'dart:convert';

import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/core/ads/consent_gateway.dart';
import 'package:limiar/core/ads/rewarded_factory.dart';
import 'package:limiar/core/ads/rewarded_service.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/profile_screen.dart';
import 'package:limiar/features/profile/wallet_store.dart';
import 'package:limiar/features/rewards/rewards_api.dart';
import 'package:limiar/features/rewards/rewards_controller.dart';
import 'package:limiar/features/shop/shop_api.dart';
import 'package:limiar/features/shop/shop_controller.dart';

import '../support/ads_fakes.dart';
import '../support/auth_fakes.dart';
import '../support/rewards_fakes.dart';
import '../support/shop_fakes.dart';

const String _ads = 'plugins.flutter.io/google_mobile_ads';
const String _ump = '$_ads/ump';
const StandardMethodCodec _codec = StandardMethodCodec();

/// Lado nativo simulado: guarda o que o app pediu ao SDK e responde como o UMP numa sessão nova (o
/// requisito das opções de privacidade só é conhecido depois de a atualização **terminar**).
class _NativeSdk {
  _NativeSdk() {
    final m = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    m.setMockMessageHandler(_ump, _onUmp);
    m.setMockMessageHandler(_ads, (ByteData? _) async {
      adsCalls++;
      return _codec.encodeSuccessEnvelope(null);
    });
  }

  /// Métodos do UMP pedidos, na ordem.
  final List<String> calls = <String>[];

  /// Chamadas ao canal de anúncios (`initialize`, `load`, `show`).
  int adsCalls = 0;

  Duration updateDelay = const Duration(milliseconds: 30);
  bool updateFails = false;

  /// 0 = não exigido, 1 = exigido, 2 = desconhecido.
  int storedRequirement = 2;
  int requirementAfterUpdate = 1;

  int get updates =>
      calls.where((c) => c.endsWith('#requestConsentInfoUpdate')).length;

  Future<ByteData?> _onUmp(ByteData? message) async {
    // os parâmetros usam o codec do plugin: lê só o nome do método (1º valor, string curta)
    final bytes = message!.buffer.asUint8List(message.offsetInBytes);
    final method = utf8.decode(bytes.sublist(2, 2 + bytes[1]));
    calls.add(method);
    if (method.endsWith('#requestConsentInfoUpdate')) {
      await Future<void>.delayed(updateDelay);
      if (updateFails) {
        return _codec.encodeErrorEnvelope(code: '2', message: 'sem rede');
      }
      storedRequirement = requirementAfterUpdate;
      return _codec.encodeSuccessEnvelope(null);
    }
    if (method.endsWith('#getPrivacyOptionsRequirementStatus')) {
      return _codec.encodeSuccessEnvelope(storedRequirement);
    }
    return _codec.encodeSuccessEnvelope(null);
  }

  void dispose() {
    final m = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    m.setMockMessageHandler(_ump, null);
    m.setMockMessageHandler(_ads, null);
  }
}

/// Sessão cujo access token vence quando o teste chama [expire].
class _Expiring {
  _Expiring(RestClient server) {
    client = AuthedRestClient(
      rest: server,
      session: AuthSession(
        api: auth,
        store: MemoryTokenStore(
          tokens: fakeTokens(
            1,
            expiresAt: _now.millisecondsSinceEpoch + 10 * 60 * 1000,
          ),
        ),
        platform: 'android',
        appVersion: '1',
        now: () => _now,
      ),
    );
  }

  DateTime _now = DateTime.utc(2026, 12, 21, 12);
  final FakeAuthApi auth = FakeAuthApi();
  late final AuthedRestClient client;

  void expire(AuthFailure failure) {
    _now = _now.add(const Duration(minutes: 30));
    auth.script.add(AuthException(failure));
  }
}

class _ClaimThrows extends FakeRewardsApi {
  _ClaimThrows(this.error);
  final Object error;

  @override
  Future<ClaimOutcome> claim() async {
    claimCalls++;
    throw error;
  }
}

/// Cliente que lança [error] (se houver) em vez de ir ao servidor.
class _Throwing implements RestClient {
  _Throwing(this._inner);
  final RestClient _inner;
  Object? error;

  @override
  Future<RestResponse> send(RestRequest request) async {
    final e = error;
    if (e != null) throw e;
    return _inner.send(request);
  }
}

RewardsController _rewards(RewardsApi api, {RewardedService? rewarded}) =>
    RewardsController(
      api: api,
      clock: ServerClock(),
      rewarded: rewarded,
      delay: (_) async {},
      pollAttempts: 3,
    );

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  group('#142: consentimento a partir do Perfil', () {
    late _NativeSdk sdk;
    setUp(() => sdk = _NativeSdk());
    tearDown(() => sdk.dispose());

    test('espera a atualização terminar antes de ler o requisito', () async {
      final required = await UmpConsentGateway(flavor: Flavor.prod)
          .privacyOptionsRequired();
      expect(required, isTrue);
      expect(sdk.calls, <String>[
        'ConsentInformation#requestConsentInfoUpdate',
        'ConsentInformation#getPrivacyOptionsRequirementStatus',
      ]);
      expect(sdk.adsCalls, 0);
    });

    test(
      'falha na atualização: vale o valor guardado, exigido ou não',
      () async {
        sdk.updateFails = true;
        for (final (stored, expected) in <(int, bool)>[
          (1, true),
          (0, false),
          (2, false),
        ]) {
          sdk.storedRequirement = stored;
          expect(
            await UmpConsentGateway(flavor: Flavor.prod)
                .privacyOptionsRequired(),
            expected,
            reason: 'guardado: $stored',
          );
        }
      },
    );

    testWidgets('20 s sem resposta: vale o valor guardado', (tester) async {
      sdk
        ..updateDelay = const Duration(minutes: 5)
        ..storedRequirement = 1;
      bool? answer;
      unawaited(
        UmpConsentGateway(flavor: Flavor.prod)
            .privacyOptionsRequired()
            .then((v) => answer = v),
      );
      await tester.pump(const Duration(seconds: 19));
      expect(answer, isNull);
      await tester.pump(const Duration(seconds: 2));
      await tester.pump();
      expect(answer, isTrue);
      await tester.pump(const Duration(minutes: 5)); // esvazia o timer do falso
    });

    /// SEC-R142-02: o vídeo confere o ID do bloco **antes** do consentimento, então um build sem
    /// bloco real nunca fala com o Google por ele; o Perfil tem a mesma guarda (P-249).
    testWidgets(
      'SEC_R142_02_perfil_nao_fala_com_o_google_num_build_sem_bloco_de_anuncio',
      (tester) async {
        final server = FakeShopServer();
        final session = _Expiring(server);
        final service = createRewardedService(
          client: session.client,
          session: AuthSession(
            api: FakeAuthApi(),
            store: MemoryTokenStore(tokens: fakeTokens(1)),
            platform: 'android',
            appVersion: '1',
            now: () => DateTime.utc(2000),
          ),
          flavor: Flavor.prod, // sem --dart-define: não há bloco
          isIos: false,
        );
        final video = await service.watch();
        expect(
          video,
          isA<RewardedUnavailable>().having(
            (v) => v.block,
            'block',
            RewardedBlock.noAdUnit,
          ),
        );
        expect(sdk.calls, isEmpty);

        final equipped = EquippedStore();
        final wallet = WalletStore(api: ProfileApi(session.client));
        addTearDown(() {
          wallet.dispose();
          equipped.dispose();
        });
        await tester.pumpWidget(
          screenHarness(
            ProfileScreen(
              displayName: 'Jogador_1',
              equipped: equipped,
              wallet: wallet,
              rewarded: service,
            ),
          ),
        );
        await tester.pump(const Duration(milliseconds: 50));
        await tester.pump();

        // nenhuma chamada ao UMP, nenhum anúncio e nada ao servidor
        expect(sdk.calls, isEmpty);
        expect(find.text(kAdPrivacyLabel), findsNothing);
        expect(sdk.adsCalls, 0);
        expect(server.requests, isEmpty);
      },
    );
  });

  group(
    '#142: o Perfil atualiza o consentimento uma vez por sessão (P-249)',
    () {
      late _NativeSdk sdk;
      setUp(() => sdk = _NativeSdk());
      tearDown(() => sdk.dispose());

      Future<void> openProfile(
        WidgetTester tester,
        RewardedService service,
      ) async {
        final equipped = EquippedStore();
        final wallet = WalletStore(
          api: ProfileApi(_Expiring(FakeShopServer()).client),
        );
        addTearDown(() {
          wallet.dispose();
          equipped.dispose();
        });
        await tester.pumpWidget(
          screenHarness(
            ProfileScreen(
              key: UniqueKey(), // tela nova: como sair do Perfil e voltar
              displayName: 'Jogador_1',
              equipped: equipped,
              wallet: wallet,
              rewarded: service,
            ),
          ),
        );
      }

      RewardedService service() => fakeRewarded(
        FakeAdsApi(),
        FakeAdGateway(),
        consent: UmpConsentGateway(flavor: Flavor.prod),
      );

      Future<void> settle(WidgetTester tester) async {
        await tester.pump(const Duration(milliseconds: 50));
        await tester.pump();
      }

      testWidgets('aberto duas vezes: uma atualização', (tester) async {
        final s = service();
        await openProfile(tester, s);
        await settle(tester);
        await openProfile(tester, s);
        await settle(tester);
        expect(sdk.updates, 1);
        expect(find.text(kAdPrivacyLabel), findsOneWidget);
      });

      testWidgets('reaberto com a atualização ainda em voo: uma atualização', (
        tester,
      ) async {
        final s = service();
        await openProfile(tester, s);
        await tester.pump(const Duration(milliseconds: 5));
        await openProfile(tester, s);
        await settle(tester);
        expect(sdk.updates, 1);
        expect(find.text(kAdPrivacyLabel), findsOneWidget);
      });

      testWidgets('atualização que falha: a abertura seguinte tenta de novo', (
        tester,
      ) async {
        final s = service();
        sdk.updateFails = true;
        await openProfile(tester, s);
        await settle(tester);
        expect(sdk.updates, 1);
        expect(find.text(kAdPrivacyLabel), findsNothing);

        sdk.updateFails = false;
        await openProfile(tester, s);
        await settle(tester);
        expect(sdk.updates, 2);
        expect(find.text(kAdPrivacyLabel), findsOneWidget);

        await openProfile(tester, s);
        await settle(tester);
        expect(sdk.updates, 2);
      });

      testWidgets('sem resposta em 20 s: a abertura seguinte tenta de novo', (
        tester,
      ) async {
        final s = service();
        sdk.updateDelay = const Duration(minutes: 5);
        await openProfile(tester, s);
        await tester.pump(const Duration(seconds: 21));
        await openProfile(tester, s);
        await tester.pump(const Duration(milliseconds: 1));
        expect(sdk.updates, 2);
        await tester.pump(const Duration(minutes: 6)); // esvazia os timers
      });

      test('o vídeo segue atualizando a cada vez, e a atualização dele vale ao '
          'Perfil', () async {
        final gateway = UmpConsentGateway(flavor: Flavor.prod);
        await gateway.gather();
        await gateway.gather();
        expect(sdk.updates, 2);
        expect(await gateway.privacyOptionsRequired(), isTrue);
        expect(sdk.updates, 2);
      });
    },
  );

  group('#142: AuthException na loja', () {
    for (final failure in AuthFailure.values) {
      test(
        '${failure.name}: comprar e equipar liberam a loja, sem débito',
        () async {
          for (final action in <Future<void> Function(ShopController)>[
            (s) => s.buy('back_waves'),
            (s) => s.equip('avatar_owl'),
          ]) {
            final server = FakeShopServer(balance: 3150);
            final session = _Expiring(server);
            final equipped = EquippedStore();
            final wallet = WalletStore(api: ProfileApi(session.client));
            final shop = ShopController(
              api: ShopApi(session.client),
              equipped: equipped,
              wallet: wallet,
            );
            await shop.load();
            final sent = server.requests.length;
            session.expire(failure);
            await action(shop);
            expect(shop.busySku, isNull);
            expect(shop.phase, ShopPhase.ready);
            expect(shop.notice, isNull);
            expect(server.requests, hasLength(sent));
            expect(server.debits, 0);
            expect(
              shop.items.singleWhere((i) => i.sku == 'back_waves').owned,
              isFalse,
            );
            expect(equipped.skuOf(CosmeticType.avatar), 'avatar_fox');
            shop.dispose();
            wallet.dispose();
            equipped.dispose();
          }
        },
      );
    }

    test('compra gravada com a resposta perdida, depois refresh sem rede: a mesma chave, um débito', () async {
      final server = FakeShopServer(balance: 3150)..dropPurchaseResponses = 1;
      final session = _Expiring(server);
      final equipped = EquippedStore();
      final wallet = WalletStore(api: ProfileApi(session.client));
      final shop = ShopController(
        api: ShopApi(session.client),
        equipped: equipped,
        wallet: wallet,
      );
      await shop.load();
      await shop.buy('back_waves'); // o servidor debitou; o app não soube
      expect(server.debits, 1);
      session.expire(AuthFailure.network);
      await shop.buy('back_waves'); // o token não saiu
      expect(shop.error, kShopNetworkError);
      await shop.buy('back_waves'); // voltou: replay
      final keys = server.requests
          .where((r) => r.path == '/api/shop/purchase')
          .map((r) => (r.body! as Map<String, dynamic>)['idempotencyKey'])
          .toList();
      expect(keys, hasLength(2));
      expect(keys.toSet(), hasLength(1));
      expect(server.debits, 1);
      expect(wallet.balance, server.balance);
      shop.dispose();
      wallet.dispose();
      equipped.dispose();
    });
  });

  group(
    '#142: AuthException nas Recompensas não credita nem anuncia crédito',
    () {
      for (final failure in AuthFailure.values) {
        test('${failure.name}: resgate e confirmação do vídeo', () async {
          final error = AuthException(failure);
          final claim = _rewards(_ClaimThrows(error)..statuses.add(status()));
          await claim.load();
          await claim.claim();
          expect(claim.phase, RewardsPhase.ready);
          expect(claim.lastClaim, isNull);
          expect(claim.notice, isNull);
          expect(claim.balance, 3150);
          expect(claim.status!.dailyLogin.claimedToday, isFalse);
          claim.dispose();

          final video = _rewards(
            FakeRewardsApi()..statuses.addAll(<Object>[status(), error]),
            rewarded: fakeRewarded(FakeAdsApi(), FakeAdGateway()),
          );
          await video.load();
          await video.watchVideo();
          expect(video.video, VideoPhase.idle);
          expect(video.notice, kVideoPending); // "entram quando o servidor…"
          expect(video.balance, 3150);
          expect(video.status!.ads.usedToday, 1);
          video.dispose();
        });
      }

      /// SEC-R142-01: um erro que não é `AuthException` (Keychain/Keystore, TLS fora do handshake)
      /// não prende a tela. O pedido pode ter chegado ao servidor: o app não afirma crédito nem a
      /// falta dele, e o saldo segue o último que o servidor mandou (P-248).
      test(
        'SEC_R142_01_resgate_com_erro_que_nao_e_auth_nao_prende_a_tela',
        () async {
          final api = _ClaimThrows(PlatformException(code: 'keystore'))
            ..statuses.add(status());
          final c = _rewards(api);
          await c.load();
          await c.claim();
          expect(c.phase, RewardsPhase.ready);
          expect(c.error, kRewardsClaimUnknown);
          expect(c.lastClaim, isNull);
          expect(c.notice, isNull);
          expect(c.status!.dailyLogin.claimedToday, isFalse);
          expect(c.balance, 3150);

          final before = api.statusCalls;
          await c.load();
          expect(api.statusCalls, before + 1);
          expect(c.error, isNull);
          await c.claim();
          expect(api.claimCalls, 2);
          expect(c.phase, RewardsPhase.ready);
          c.dispose();
        },
      );

      test(
        'load() das Recompensas com erro inesperado: sai do loading',
        () async {
          final api = FakeRewardsApi()
            ..statuses.addAll(<Object>[
              PlatformException(code: 'keystore'),
              status(),
              Exception('TLS'),
            ]);
          final c = _rewards(api);
          await c.load();
          expect(c.phase, RewardsPhase.failed);
          expect(c.error, kRewardsLoadError);
          await c.load();
          expect(c.phase, RewardsPhase.ready);
          // já com status na tela: continua usável, com o saldo do servidor
          await c.load();
          expect(c.phase, RewardsPhase.ready);
          expect(c.error, kRewardsLoadError);
          expect(c.balance, 3150);
          c.dispose();
        },
      );
    },
  );

  group('load() da loja com erro inesperado (P-248)', () {
    test('sai do loading, e a abertura seguinte carrega', () async {
      final server = _Throwing(FakeShopServer(balance: 3150))
        ..error = PlatformException(code: 'keystore');
      final equipped = EquippedStore();
      final wallet = WalletStore(api: ProfileApi(authedFor(server)));
      final shop = ShopController(
        api: ShopApi(authedFor(server)),
        equipped: equipped,
        wallet: wallet,
      );
      await shop.load();
      expect(shop.phase, ShopPhase.failed);
      expect(shop.error, kShopLoadError);
      server.error = null;
      await shop.load();
      expect(shop.phase, ShopPhase.ready);
      expect(shop.error, isNull);
      // já com o catálogo na tela: continua usável
      server.error = StateError('TLS');
      await shop.load();
      expect(shop.phase, ShopPhase.ready);
      expect(shop.error, kShopLoadError);
      shop.dispose();
      wallet.dispose();
      equipped.dispose();
    });
  });
}
