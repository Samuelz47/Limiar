/// Revisão do Security do #147 (o Perfil chama o UMP menos; Recompensas e loja se recuperam de
/// qualquer erro), pós-merge (D-113): `docs/reviews/m4-146-147-security-review.md`.
///
/// - Os `SEC_R147_*` **documentam o comportamento atual** e devem ser **invertidos** pela correção
///   (cada um diz como).
/// - Os demais são propriedades que o #147 tem de manter. O UMP é o código Dart real do plugin sobre
///   um canal simulado, sem importar o SDK de anúncios (`tools/check_ads_formats.sh --source`).
library;

import 'dart:async';
import 'dart:convert';

import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/core/ads/consent_gateway.dart';
import 'package:limiar/core/ads/rewarded_service.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/wallet_store.dart';
import 'package:limiar/features/rewards/rewards_api.dart';
import 'package:limiar/features/rewards/rewards_controller.dart';
import 'package:limiar/features/shop/shop_api.dart';
import 'package:limiar/features/shop/shop_controller.dart';

import '../support/ads_fakes.dart';
import '../support/rewards_fakes.dart';
import '../support/shop_fakes.dart';

const String _ads = 'plugins.flutter.io/google_mobile_ads';
const StandardMethodCodec _codec = StandardMethodCodec();

/// O SDK nativo simulado: o que ele **guarda** só muda quando uma atualização dá certo ou quando o
/// jogador mexe num formulário, como no UMP.
class _Ump {
  _Ump() {
    final m = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    m.setMockMessageHandler('$_ads/ump', _on);
    m.setMockMessageHandler(_ads, (ByteData? _) async {
      adsCalls++;
      return _codec.encodeSuccessEnvelope(null);
    });
  }

  final List<String> calls = <String>[];
  int adsCalls = 0;

  /// Uma por pedido de atualização: `true` = deu certo; `false` = `FormError`. Vazia = dá certo já.
  final List<Completer<bool>> replies = <Completer<bool>>[];

  /// O que o Google responderia agora (o mundo lá fora) e o que o SDK guardou.
  int requirementNow = 1;
  int requirement = 2;

  /// `null` = o canal lança.
  bool? canRequestAds = true;
  int consentStatus = 3; // Android: 1 = não exigido, 2 = exigido, 3 = respondido

  int count(String method) => calls.where((c) => c.endsWith('#$method')).length;
  int get updates => count('requestConsentInfoUpdate');

  Future<ByteData?> _on(ByteData? message) async {
    final bytes = message!.buffer.asUint8List(message.offsetInBytes);
    final method = utf8.decode(bytes.sublist(2, 2 + bytes[1]));
    calls.add(method);
    switch (method.split('#').last) {
      case 'requestConsentInfoUpdate':
        final ok = replies.isEmpty || await replies.removeAt(0).future;
        if (!ok) {
          return _codec.encodeErrorEnvelope(code: '2', message: 'sem rede');
        }
        requirement = requirementNow;
        return _codec.encodeSuccessEnvelope(null);
      case 'getPrivacyOptionsRequirementStatus':
        return _codec.encodeSuccessEnvelope(requirement);
      case 'canRequestAds':
        final can = canRequestAds;
        return can == null
            ? _codec.encodeErrorEnvelope(code: '0', message: 'erro')
            : _codec.encodeSuccessEnvelope(can);
      case 'getConsentStatus':
        return _codec.encodeSuccessEnvelope(consentStatus);
    }
    return _codec.encodeSuccessEnvelope(null);
  }

  void dispose() {
    final m = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    m.setMockMessageHandler('$_ads/ump', null);
    m.setMockMessageHandler(_ads, null);
  }
}

/// Servidor de Recompensas mínimo: um resgate por dia. [failAfter] processa o pedido e aí falha com
/// um erro que o app não conhece (a resposta se perdeu depois do crédito).
class _RewardsServer implements RestClient {
  int balance = 3150;
  int credits = 0;
  Object? failAfter;

  @override
  Future<RestResponse> send(RestRequest request) async {
    if (request.path == '/api/rewards/status') {
      return RestResponse(200, <String, dynamic>{
        'dailyLogin': <String, dynamic>{
          'claimedToday': credits > 0,
          'streakDay': 3,
          'nextAmount': 300,
        },
        'ads': <String, dynamic>{'usedToday': 0, 'max': 3, 'amount': 300},
        'nextResetUtc': '2026-12-23T00:00:00Z',
        'balance': balance,
      });
    }
    if (credits > 0) {
      return const RestResponse(409, <String, dynamic>{
        'error': <String, dynamic>{'code': 'ALREADY_CLAIMED', 'message': ''},
      });
    }
    credits++;
    balance += 300;
    final e = failAfter;
    if (e != null) throw e;
    return RestResponse(200, <String, dynamic>{
      'amount': 300,
      'streakDay': 3,
      'balance': balance,
    });
  }
}

/// Lança [error] uma vez, **depois** de o servidor processar a compra.
class _LosesPurchase implements RestClient {
  _LosesPurchase(this._inner, this.error);
  final RestClient _inner;
  Object? error;

  @override
  Future<RestResponse> send(RestRequest request) async {
    final res = await _inner.send(request);
    final e = error;
    if (e != null && request.path == '/api/shop/purchase') {
      error = null;
      throw e;
    }
    return res;
  }
}

RewardsController _rewards(RewardsApi api, {RewardedService? rewarded}) =>
    RewardsController(
      api: api,
      clock: ServerClock(),
      rewarded: rewarded,
      delay: (_) async {},
      pollAttempts: 5,
    );

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  group('#147: uma atualização do UMP por sessão', () {
    late _Ump ump;
    setUp(() => ump = _Ump());
    tearDown(() => ump.dispose());

    test('só a atualização é poupada: o requisito é relido do SDK a cada vez',
        () async {
      final g = UmpConsentGateway(flavor: Flavor.prod);
      expect(await g.privacyOptionsRequired(), isTrue);
      ump.requirement = 0; // a escolha no formulário mudou o que o SDK guarda
      expect(await g.privacyOptionsRequired(), isFalse);
      ump.requirement = 1;
      expect(await g.privacyOptionsRequired(), isTrue);
      expect(ump.updates, 1);
    });

    /// A atualização que o Perfil já fez nunca serve de consentimento para o vídeo: ele refaz o
    /// fluxo inteiro, e sem `canRequestAds` não há sessão nem anúncio.
    test('depois do Perfil, o vídeo refaz o consentimento e falha fechado',
        () async {
      for (final can in <bool?>[false, null]) {
        for (final updateOk in <bool>[true, false]) {
          final api = FakeAdsApi();
          final ads = FakeAdGateway();
          final s = fakeRewarded(
            api,
            ads,
            consent: UmpConsentGateway(flavor: Flavor.prod),
          );
          await s.privacyOptionsRequired();
          final before = ump.updates;
          ump
            ..canRequestAds = can
            ..replies.add(Completer<bool>()..complete(updateOk));
          final r = await s.watch();
          final why = 'canRequestAds: $can, atualização: $updateOk';
          expect(
            r,
            isA<RewardedUnavailable>()
                .having((v) => v.block, 'block', RewardedBlock.consentRequired),
            reason: why,
          );
          expect(ump.updates, before + 1, reason: why);
          expect(api.openCalls, 0, reason: why);
          expect(ads.calls, isEmpty, reason: why);
          expect(ump.adsCalls, 0, reason: why);
        }
      }
      // o formulário só depois de uma atualização que deu certo
      expect(ump.count('loadAndShowConsentFormIfRequired'), 2);
    });

    test('atualização do vídeo que falha não apaga nem finge a do Perfil',
        () async {
      final g = UmpConsentGateway(flavor: Flavor.prod);
      ump.replies.add(Completer<bool>()..complete(false));
      await g.gather(); // falhou: o Perfil ainda deve a dele
      expect(await g.privacyOptionsRequired(), isTrue);
      expect(ump.updates, 2);
    });

    testWidgets('resposta que chega depois dos 20 s ainda vale à sessão',
        (tester) async {
      final late = Completer<bool>();
      ump.replies.add(late);
      final g = UmpConsentGateway(flavor: Flavor.prod);
      bool? first;
      unawaited(g.privacyOptionsRequired().then((v) => first = v));
      await tester.pump(const Duration(seconds: 21));
      await tester.pump();
      expect(first, isFalse); // o guardado: desconhecido
      late.complete(true);
      await tester.pump();
      expect(await g.privacyOptionsRequired(), isTrue);
      expect(ump.updates, 1);
    });

    /// **SEC-R147-01 (Info).** O Google pede uma atualização a cada **abertura** do app; aqui ela
    /// vale enquanto o **processo** viver, que no celular pode ser dias em segundo plano. Se a
    /// exigência mudar nesse meio-tempo (viagem, mensagem publicada no AdMob), o Perfil não mostra o
    /// botão até um vídeo ou até o app ser fechado de verdade. O pedido de anúncio não é afetado.
    /// Correção: a atualização vencer (ex.: 24 h) ou ser refeita na volta do segundo plano depois
    /// desse prazo. Inverter: a 2ª leitura passa a ser `true`, com `updates == 2`, passado o prazo.
    test('SEC_R147_01_exigencia_que_muda_com_o_app_vivo_so_aparece_apos_um_video',
        () async {
      ump.requirementNow = 0;
      final g = UmpConsentGateway(flavor: Flavor.prod);
      expect(await g.privacyOptionsRequired(), isFalse);
      ump.requirementNow = 1;
      expect(await g.privacyOptionsRequired(), isFalse);
      expect(ump.updates, 1);
      await g.gather();
      expect(await g.privacyOptionsRequired(), isTrue);
    });

    /// **SEC-R147-02 (Info).** O Perfil não repete a própria atualização em voo, mas ela e a do
    /// vídeo ainda vão as duas ao SDK, nas duas ordens. A documentação do Google não diz se elas
    /// convivem (P-215 e). Correção: `gather()` e Perfil esperarem a **mesma** atualização em voo.
    /// Inverter: `updates == 1` nas duas ordens.
    test('SEC_R147_02_perfil_e_video_juntos_mandam_duas_atualizacoes',
        () async {
      for (final profileFirst in <bool>[true, false]) {
        final a = Completer<bool>();
        final b = Completer<bool>();
        ump
          ..calls.clear()
          ..replies.addAll(<Completer<bool>>[a, b]);
        final g = UmpConsentGateway(flavor: Flavor.prod);
        final Future<Object> first =
            profileFirst ? g.privacyOptionsRequired() : g.gather();
        final Future<Object> second =
            profileFirst ? g.gather() : g.privacyOptionsRequired();
        await pumpEventQueue();
        expect(ump.updates, 2, reason: 'Perfil primeiro: $profileFirst');
        a.complete(true);
        b.complete(true);
        await Future.wait(<Future<Object>>[first, second]);
      }
    });
  });

  group('#147: resgate com desfecho desconhecido', () {
    test('o servidor creditou e a resposta se perdeu: tentar de novo não '
        'credita duas vezes, e o saldo certo aparece', () async {
      for (final error in <Object>[
        PlatformException(code: 'keystore'),
        const FormatException('utf8'),
        StateError('TLS'),
      ]) {
        final server = _RewardsServer()..failAfter = error;
        final c = _rewards(RewardsApi(authedFor(server)));
        await c.load();
        await c.claim();
        expect(server.credits, 1);
        expect(c.phase, RewardsPhase.ready);
        expect(c.lastClaim, isNull);
        expect(c.notice, isNull);
        expect(c.balance, 3150); // não inventa o crédito
        // o aviso não afirma nem nega o crédito
        expect(c.error, isNot(matches(RegExp(r'\d|creditad|resgatad'))));

        await c.claim();
        expect(server.credits, 1);
        expect(c.phase, RewardsPhase.ready);
        expect(c.status!.dailyLogin.claimedToday, isTrue);
        expect(c.balance, 3450);
        expect(c.lastClaim, isNull);
        c.dispose();
      }
    });
  });

  group('erro desconhecido fora do resgate', () {
    /// **SEC-R147-03 (Info, anterior ao #147).** A P-248 cobriu o resgate e os dois `load()`. No
    /// vídeo já visto, um erro que não é de rede, formato nem auth **para** as consultas na 1ª
    /// falha: a tela destrava, mas sem aviso, e o crédito que o servidor fez não aparece. Correção:
    /// `on Object` na volta da consulta. Inverter: `watchVideo()` completa, com 3 consultas ao
    /// todo e o aviso de vídeo confirmado.
    test('SEC_R147_03_video_visto_com_erro_desconhecido_para_de_consultar',
        () async {
      final api = FakeRewardsApi()
        ..statuses.addAll(<Object>[
          status(adsUsed: 0),
          PlatformException(code: 'keystore'),
          status(adsUsed: 1, balance: 3450), // o servidor já creditou
        ]);
      final c = _rewards(
        api,
        rewarded: fakeRewarded(FakeAdsApi(), FakeAdGateway()),
      );
      await c.load();
      await expectLater(c.watchVideo(), throwsA(isA<PlatformException>()));
      expect(api.statusCalls, 2);
      expect(c.video, VideoPhase.idle);
      expect(c.balance, 3150);
      expect(c.notice, isNull);
      expect(c.error, isNull);
      c.dispose();
    });

    /// Também sem aviso (SEC-R147-03), mas a loja destrava e a chave fica guardada: um débito só.
    test('compra debitada com erro desconhecido: a mesma chave, um débito',
        () async {
      final server = FakeShopServer(balance: 3150);
      final client = authedFor(
        _LosesPurchase(server, PlatformException(code: 'keystore')),
      );
      final equipped = EquippedStore();
      final wallet = WalletStore(api: ProfileApi(client));
      final shop = ShopController(
        api: ShopApi(client),
        equipped: equipped,
        wallet: wallet,
      );
      await shop.load();
      await expectLater(
        shop.buy('back_waves'),
        throwsA(isA<PlatformException>()),
      );
      expect(server.debits, 1);
      expect(shop.busySku, isNull);
      expect(shop.notice, isNull);
      await shop.buy('back_waves');
      expect(server.debits, 1);
      expect(wallet.balance, server.balance);
      expect(
        shop.items.singleWhere((i) => i.sku == 'back_waves').owned,
        isTrue,
      );
      shop.dispose();
      wallet.dispose();
      equipped.dispose();
    });
  });
}
