/// Revisão do Security do #131 (M4-T10, Loja e Perfil) e do #132 (M4-T28, consentimento dos
/// anúncios), pós-merge (P-205, D-099): `docs/reviews/m4-t10-t28-131-132-security-review.md`.
///
/// - **SEC-R131-01** (documenta; inverter na P-214): uma `AuthException` da sessão (refresh sem rede,
///   conta perdida ou bloqueada) escapa de `ShopApi`/`ShopController`. A compra deixa `busySku` preso
///   (a loja ignora todo toque até reabrir o app) e o `load()` da primeira abertura fica em `loading`.
///   Não mexe em fichas: o servidor nunca recebeu o pedido, e a chave da compra fica guardada.
/// - **SEC-R132-02** (documenta; inverter na P-216): `privacyOptionsRequired()` lê o requisito do UMP
///   sem atualizar as informações de consentimento na sessão do app.
/// - Propriedades (regra de ouro 1 e escopo dos anúncios) que o #131 e o #132 têm de manter.
///
/// Este arquivo não cita nomes de formato proibido nem importa o SDK de anúncios: a guarda
/// `tools/check_ads_formats.sh --source` varre `test/` e só isenta os arquivos dela.
library;

import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/net/hub_client.dart' show newCommandId;
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/wallet_store.dart';
import 'package:limiar/features/shop/shop_api.dart';
import 'package:limiar/features/shop/shop_controller.dart';

import '../support/auth_fakes.dart';
import '../support/shop_fakes.dart';

/// Relógio que o teste avança: o access token "vence" quando o teste quer.
class _Clock {
  DateTime t = DateTime.utc(2026, 12, 20, 12);
  DateTime now() => t;
}

/// Sessão com um access token de 10 min a partir de [clock] e o [api] de auth falso.
AuthSession _session(_Clock clock, FakeAuthApi api) => AuthSession(
      api: api,
      store: MemoryTokenStore(
        tokens: fakeTokens(
          1,
          expiresAt: clock.t.millisecondsSinceEpoch + 10 * 60 * 1000,
        ),
      ),
      platform: 'android',
      appVersion: '1',
      now: clock.now,
    );

({ShopController shop, WalletStore wallet, EquippedStore equipped}) _shopOn(
  AuthedRestClient client, {
  String Function()? newKey,
}) {
  final equipped = EquippedStore();
  final wallet = WalletStore(api: ProfileApi(client));
  final shop = ShopController(
    api: ShopApi(client),
    equipped: equipped,
    wallet: wallet,
    newKey: newKey,
  );
  return (shop: shop, wallet: wallet, equipped: equipped);
}

Iterable<File> _dartFiles(String dir) => Directory(dir)
    .listSync(recursive: true)
    .whereType<File>()
    .where((f) => f.path.endsWith('.dart'));

String _code(String line) => line.split('//').first;

void main() {
  group('SEC-R131-01: AuthException da sessão escapa da loja (P-214)', () {
    test(
        'SEC_R131_01_compra_com_refresh_sem_rede_deixa_a_loja_presa (documenta: inverter na P-214)',
        () async {
      final clock = _Clock();
      final auth = FakeAuthApi();
      final server = FakeShopServer(balance: 3150);
      final client =
          AuthedRestClient(rest: server, session: _session(clock, auth));
      final s = _shopOn(client);
      await s.shop.load();
      expect(s.shop.phase, ShopPhase.ready);

      // O access token vence e o refresh fica sem rede (o caso comum: o app volta do fundo sem sinal).
      clock.t = clock.t.add(const Duration(minutes: 30));
      auth.script.add(const AuthException(AuthFailure.network));
      final before = server.requests.length;

      // Hoje: a exceção sobe da compra (o toque da tela usa `unawaited`, então vira erro sem dono).
      await expectLater(
        s.shop.buy('back_waves'),
        throwsA(isA<AuthException>()),
      );
      // Nada chegou ao servidor: nenhuma ficha em jogo.
      expect(server.requests.length, before);
      expect(server.debits, 0);
      // Mas a loja ficou presa: `busySku` não volta a `null` e nenhum aviso aparece...
      expect(s.shop.busySku, 'back_waves');
      expect(s.shop.error, isNull);
      // ...e, com a rede de volta, o próximo toque (de qualquer item) é ignorado em silêncio.
      await s.shop.buy('avatar_cat');
      await s.shop.equip('avatar_owl');
      expect(server.requests.length, before);
      // INVERTER (P-214): `buy` termina sem lançar, com `busySku == null`, o aviso de rede
      // (`kShopNetworkError`) e a **mesma** chave guardada para a próxima tentativa.

      s.shop.dispose();
      s.wallet.dispose();
      s.equipped.dispose();
    });

    test(
        'SEC_R131_01_primeira_abertura_sem_refresh_fica_em_loading (documenta: inverter na P-214)',
        () async {
      final clock = _Clock();
      final auth = FakeAuthApi();
      final server = FakeShopServer();
      final client =
          AuthedRestClient(rest: server, session: _session(clock, auth));
      final s = _shopOn(client);
      clock.t = clock.t.add(const Duration(minutes: 30));
      auth.script.add(const AuthException(AuthFailure.network));

      await expectLater(s.shop.load(), throwsA(isA<AuthException>()));
      // A tela mostra o carregando para sempre, sem "tentar de novo".
      expect(s.shop.phase, ShopPhase.loading);
      expect(s.shop.error, isNull);
      // INVERTER (P-214): `phase == failed` e `error == kShopNetworkError` (a tela oferece tentar
      // de novo, como no `RestNetworkException`).

      s.shop.dispose();
      s.wallet.dispose();
      s.equipped.dispose();
    });

    test(
        'controle: sem rede na própria chamada (RestNetworkException) a loja se recupera',
        () async {
      final server = FakeShopServer(balance: 3150)..dropPurchaseResponses = 1;
      final s = _shopOn(authedFor(server));
      await s.shop.load();
      await s.shop.buy('back_waves');
      expect(s.shop.busySku, isNull);
      expect(s.shop.error, kShopNetworkError);
      // a repetição usa a mesma chave: o servidor devolve o desfecho gravado, sem 2º débito
      await s.shop.buy('back_waves');
      expect(server.debits, 1);
      expect(s.wallet.balance, server.balance);
      s.shop.dispose();
      s.wallet.dispose();
      s.equipped.dispose();
    });
  });

  group('#131: o cliente não calcula saldo nem posse (regra de ouro 1)', () {
    test(
        'o saldo mostrado depois da compra é o número do servidor, mesmo que não "feche a conta"',
        () async {
      // Servidor que devolve um saldo que não é `antes − preço` (ex.: um crédito de vídeo entrou no
      // meio): o app mostra o do servidor, nunca o que calcularia.
      final server = _OddBalanceServer();
      final s = _shopOn(authedFor(server));
      await s.shop.load();
      await s.shop.buy('back_waves');
      expect(s.wallet.balance, _OddBalanceServer.balanceAfter);
      expect(s.shop.balance, _OddBalanceServer.balanceAfter);
      s.shop.dispose();
      s.wallet.dispose();
      s.equipped.dispose();
    });

    test(
        'a compra leva só sku e idempotencyKey (nada de preço, saldo ou posse)',
        () async {
      final server = FakeShopServer(balance: 50000);
      final s = _shopOn(authedFor(server), newKey: newCommandId);
      await s.shop.load();
      await s.shop.buy('back_waves');
      await s.shop.buy('avatar_cat');
      final buys = server.requests
          .where((r) => r.path == '/api/shop/purchase')
          .map((r) => r.body! as Map<String, dynamic>)
          .toList();
      expect(buys, hasLength(2));
      final uuid = RegExp(
        r'^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$',
      );
      for (final b in buys) {
        expect(b.keys.toSet(), <String>{'sku', 'idempotencyKey'});
        // o servidor só aceita uuid (`Guid.TryParse`), e a chave sai do `Random.secure`
        expect(uuid.hasMatch(b['idempotencyKey'] as String), isTrue);
      }
      expect(buys[0]['idempotencyKey'], isNot(buys[1]['idempotencyKey']));
      s.shop.dispose();
      s.wallet.dispose();
      s.equipped.dispose();
    });

    test(
        'nenhuma conta com saldo ou preço no código da loja, do perfil e do lobby',
        () {
      // Saldo e preço só são lidos e mostrados. Uma soma ou subtração com eles é o cliente
      // calculando saldo (o servidor manda o número pronto).
      // Linha que cita saldo/preço (fora de string) e tem operador aritmético (`a - b`, `-=`, `+=`).
      final money = RegExp(r'\b(balance|price|inPlay)\b');
      final op = RegExp(r'[\w)\]?]\s*[-+*/]\s+[\w(]|[-+*/]=|\+\+|--');
      final strings = RegExp(r"'[^']*'");
      final hits = <String>[];
      for (final dir in <String>[
        'lib/features/shop',
        'lib/features/profile',
        'lib/features/lobby',
      ]) {
        for (final f in _dartFiles(dir)) {
          final lines = f.readAsLinesSync();
          for (var i = 0; i < lines.length; i++) {
            final code = _code(lines[i]);
            if (code.trimLeft().startsWith('///')) continue;
            final bare = code.replaceAll(strings, "''");
            if (money.hasMatch(bare) && op.hasMatch(bare)) {
              hits.add('${f.path}:${i + 1}: ${lines[i].trim()}');
            }
          }
        }
      }
      expect(hits, isEmpty, reason: hits.join('\n'));
    });
  });

  group('#132: consentimento e escopo dos anúncios', () {
    test(
        'só a fábrica monta o RewardedService (ninguém pula o UMP nem o ID por flavor)',
        () {
      // O #131 ligou o vídeo ao app (`bootstrap.dart` → `createRewardedService`): todo build com
      // conta guest alcança a tela de Recompensas. A fábrica é o único lugar que escolhe o gateway
      // de consentimento (UMP) e o ID do bloco (`rewardedAdUnitId`, que recusa o de teste em prod).
      final hits = <String>[
        for (final f in _dartFiles('lib'))
          if (!f.path.endsWith('core/ads/rewarded_factory.dart') &&
              !f.path.endsWith(
                'core/ads/rewarded_service.dart',
              ) && // a definição da classe
              f
                  .readAsLinesSync()
                  .map(_code)
                  .any((l) => RegExp(r'\bRewardedService\(').hasMatch(l)))
            f.path,
      ];
      expect(hits, isEmpty, reason: hits.join('\n'));
      final factory =
          File('lib/core/ads/rewarded_factory.dart').readAsStringSync();
      expect(factory, contains('consent ?? UmpConsentGateway('));
      expect(factory, contains('rewardedAdUnitId(flavor: f'));
      final bootstrap = File('lib/app/bootstrap.dart').readAsStringSync();
      expect(
        bootstrap,
        contains('createRewardedService(client: rest, session: session)'),
      );
      // sem parâmetro de gateway ou consentimento: o app de produção usa os reais
      expect(bootstrap, isNot(contains('consent:')));
      expect(bootstrap, isNot(contains('gateway:')));
    });

    test(
        'o pedido não personalizado depende só do estado do UMP, sem atalho no gateway',
        () {
      final src = File('lib/core/ads/admob_gateway.dart')
          .readAsLinesSync()
          .map(_code)
          .join('\n');
      // um único `AdRequest`, ligado ao `personalized` que o serviço calcula do consentimento
      expect(RegExp(r'\bAdRequest\(').allMatches(src), hasLength(1));
      expect(src, contains('AdRequest(nonPersonalizedAds: !personalized)'));
      final service =
          File('lib/core/ads/rewarded_service.dart').readAsStringSync();
      expect(service, contains('personalized: consent.personalized'));
    });

    test(
        'SEC_R132_02_opcoes_de_privacidade_sem_atualizar_o_consentimento (documenta: inverter na P-216)',
        () {
      final src = File('lib/core/ads/consent_gateway.dart').readAsStringSync();
      final start = src.indexOf('Future<bool> privacyOptionsRequired()');
      expect(start, isNonNegative);
      final end = src.indexOf('@override', start);
      final body = src.substring(start, end < 0 ? src.length : end);
      // Hoje: lê o requisito direto, sem `requestConsentInfoUpdate` na sessão do app. O Google só
      // garante o valor depois da atualização; numa abertura em que o jogador ainda não tocou num
      // vídeo, o botão do Perfil (P-208) pode não aparecer na EEA.
      expect(body, contains('getPrivacyOptionsRequirementStatus'));
      expect(body, isNot(contains('_requestUpdate')));
      // INVERTER (P-216): o método (ou quem o chama no Perfil) atualiza antes de ler, sem mostrar o
      // formulário de consentimento, e um erro na atualização mantém o valor guardado.
    });
  });
}

/// Servidor de loja que devolve, na compra, um saldo que não é `antes − preço`.
class _OddBalanceServer extends FakeShopServer {
  _OddBalanceServer() : super(balance: 3150);

  static const int balanceAfter = 951;

  @override
  Future<RestResponse> send(RestRequest r) async {
    final res = await super.send(r);
    if (r.path == '/api/shop/purchase' && res.ok) {
      balance = balanceAfter;
      return const RestResponse(
        200,
        <String, Object?>{'balance': balanceAfter},
      );
    }
    return res;
  }
}
