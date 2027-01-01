/// PRV-27 no app inteiro: a mesa da sala abre pelo `TableSnapshot` em qualquer tela e a volta é para
/// a sala (`03` §3.12, S1-T7c).
library;

import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/account_controller.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/purchases/purchase_api.dart';
import 'package:limiar/core/purchases/purchase_coordinator.dart';
import 'package:limiar/core/social/social_store.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/profile/account_panel.dart';
import 'package:limiar/features/shop/chips_texts.dart';
import 'package:limiar/features/table/layout/table_screen.dart';

import '../../support/account_fakes.dart';
import '../../support/hub_fakes.dart';
import '../../support/purchase_fakes.dart';
import '../../support/social_fakes.dart';
import '../../support/table_harness.dart' show loadAppFonts, useScreen;

class _Server extends FakeSocialServer {
  _Server({this.purchases});

  final FakePurchaseServer? purchases;
  Map<String, dynamic>? room;
  bool offline = false;
  int? currentErrorStatus;
  Completer<RestResponse>? walletHold;
  Completer<RestResponse>? currentHold;

  @override
  Future<RestResponse> send(RestRequest r) async {
    if (r.path.startsWith('/api/purchases') && purchases != null) {
      requests.add(r);
      return purchases!.send(r);
    }
    if (r.path == '/api/wallet' && walletHold != null) {
      requests.add(r);
      return walletHold!.future;
    }
    if (r.path == '/api/invites') {
      requests.add(r);
      return const RestResponse(200, <Object?>[]);
    }
    if (r.path == '/api/rooms/private/current') {
      requests.add(r);
      if (currentHold != null) return currentHold!.future;
      if (offline) throw const RestNetworkException('sem rede');
      if (currentErrorStatus != null) {
        return RestResponse(currentErrorStatus!, <String, dynamic>{
          'error': <String, dynamic>{'code': 'RATE_LIMITED'},
        });
      }
      return room == null
          ? const RestResponse(404, <String, dynamic>{
              'error': <String, dynamic>{'code': 'NOT_FOUND'},
            })
          : RestResponse(200, room);
    }
    return super.send(r);
  }

  int count(String path) => requests.where((r) => r.path == path).length;
}

Map<String, dynamic> _room(
  String phase, {
  int version = 1,
  bool? seated,
  Map<String, dynamic>? notice,
}) => <String, dynamic>{
  'roomId': 'room-1',
  'yourMemberId': 'm1',
  'version': version,
  'refreshAfterMs': 2000,
  'blockedPresent': 0,
  'tier': 'rookie',
  'buyIn': 200,
  'link': null,
  'youAreHost': true,
  'fillWithBots': false,
  'minHumans': 4,
  'canStart': false,
  'startBlockedReason': 'NOT_ENOUGH_PEOPLE',
  'expiresAt': 1,
  'members': <Map<String, Object?>>[
    <String, Object?>{'memberId': 'm1', 'nickname': 'Corvo', 'isHost': true},
  ],
  'phase': phase,
  'start': null,
  'match': seated == null
      ? null
      : <String, dynamic>{'tableId': 'tbl_p', 'seated': seated},
  'notice': notice,
};

Map<String, dynamic> _private(Map<String, dynamic> frame) {
  (frame['payload'] as Map<String, dynamic>)
    ..['privateTable'] = true
    ..remove('leaveAfterHand');
  return frame;
}

void main() {
  setUpAll(loadAppFonts);
  late FakeTransport transport;
  late HubClient hub;
  late _Server server;
  late FakeAccountApi accountApi;
  late FakeStore store;
  late FakePurchaseServer purchaseServer;
  PurchaseCoordinator? purchases;

  Future<void> settle(WidgetTester t) async {
    for (var i = 0; i < 4; i++) {
      await t.runAsync(() => Future<void>.delayed(Duration.zero));
      await t.pump(const Duration(milliseconds: 200));
    }
  }

  Future<void> open(
    WidgetTester t, {
    bool withAccount = false,
    bool withPurchases = false,
  }) async {
    useScreen(t, logical: const Size(390, 844), dpr: 2);
    t.platformDispatcher.accessibilityFeaturesTestValue =
        const FakeAccessibilityFeatures(disableAnimations: true);
    addTearDown(t.platformDispatcher.clearAccessibilityFeaturesTestValue);
    late SocialServices social;
    store = FakeStore();
    purchaseServer = FakePurchaseServer(store);
    purchases = null;
    await t.runAsync(() async {
      transport = FakeTransport();
      hub = HubClient(
        transport: transport,
        clock: ServerClock(),
        clockSamplesOnConnect: 0,
      );
      await hub.start();
      server = _Server(purchases: withPurchases ? purchaseServer : null);
      social = await readySocial(server);
    });
    final rest = AuthedRestClient(rest: server, session: social.session);
    if (withPurchases) {
      purchases = PurchaseCoordinator(
        api: PurchaseApi(rest),
        store: store.store,
        billing: () => store,
        accountId: () => 'user-1',
        ageGate: FakeAgeGate(),
        retries: const <Duration>[],
      );
    }
    accountApi = FakeAccountApi();
    final account = AccountController(
      session: social.session,
      api: accountApi,
      store: FakeStorePlatform(),
      onAccountChanged: () {},
    );
    addTearDown(() async {
      await t.pumpWidget(const SizedBox.shrink());
      purchases?.dispose();
      account.dispose();
      await hub.dispose();
      social.session.dispose();
      social.age.dispose();
    });
    await t.pumpWidget(
      WidgetsApp(
        color: const Color(0xFF000000),
        pageRouteBuilder: <T>(settings, builder) => PageRouteBuilder<T>(
          settings: settings,
          pageBuilder: (context, a, b) => builder(context),
        ),
        home: LobbyFlow(
          hub: hub,
          rest: rest,
          social: social,
          account: withAccount ? account : null,
          purchases: purchases,
        ),
      ),
    );
    await settle(t);
    if (withAccount) {
      // A pergunta "salvar a conta?" da abertura cobre a tela até a resposta.
      await t.runAsync(account.declineSave);
      await settle(t);
    }
  }

  Future<void> tap(WidgetTester t, String label) async {
    await t.ensureVisible(find.text(label).first);
    await t.tap(find.text(label).first);
    await settle(t);
  }

  Future<void> push(WidgetTester t, Map<String, dynamic> frame) async {
    transport.push(frame);
    await settle(t);
  }

  for (final screen in ['lobby', 'Loja', 'sala']) {
    testWidgets('o snapshot abre a mesa a partir de: $screen', (t) async {
      await open(t);
      if (screen == 'Loja') await tap(t, 'Loja');
      if (screen == 'sala') {
        server.room = _room('starting');
        await tap(t, 'Amigos');
        await tap(t, 'Jogar com amigos');
      }
      await push(t, _private(playingFrame(1, tableId: 'tbl_p')));
      await push(t, _private(playingFrame(1, tableId: 'tbl_p')));
      expect(find.byType(TableScreen), findsOneWidget);
      expect(transport.calls('JoinMatchmaking'), isEmpty);
    });
  }

  testWidgets('fim da partida: volta à sala com o valor do servidor, uma vez', (
    t,
  ) async {
    await open(t);
    await push(t, _private(playingFrame(1, tableId: 'tbl_p')));
    server.room = _room(
      'waiting',
      version: 9,
      notice: <String, dynamic>{
        'code': 'MATCH_STOPPED',
        'version': 9,
        'returned': 310,
      },
    );
    await push(t, removedFrame(2, tableId: 'tbl_p'));
    expect(find.byType(TableScreen), findsNothing);
    expect(find.text('Sala de espera'), findsOneWidget);
    expect(find.text('A partida foi encerrada pelo servidor.'), findsOneWidget);
    expect(find.text('310 fichas voltaram ao seu saldo'), findsOneWidget);
    await tap(t, 'Entendi');
    await t.pump(const Duration(seconds: 2));
    await settle(t);
    expect(find.text('Fim da partida'), findsNothing);
    // Da sala volta a Amigos, e de lá ao lobby.
    await t.binding.handlePopRoute();
    await settle(t);
    expect(find.text('Jogar com amigos'), findsOneWidget);
    await t.binding.handlePopRoute();
    await settle(t);
    expect(find.text('JOGAR'), findsOneWidget);
  });

  testWidgets('tirado por AFK: o motivo aparece na sala, não no lobby', (
    t,
  ) async {
    await open(t);
    await push(t, _private(playingFrame(1, tableId: 'tbl_p')));
    server.room = _room('playing', version: 2, seated: false);
    await push(t, removedFrame(2, tableId: 'tbl_p', reason: 'afk'));
    expect(find.textContaining('inatividade'), findsOneWidget);
    expect(
      find.text('Partida em andamento. Você pode jogar a próxima.'),
      findsOneWidget,
    );
    await t.binding.handlePopRoute();
    await settle(t);
    await t.binding.handlePopRoute();
    await settle(t);
    expect(find.text('JOGAR'), findsOneWidget);
    expect(find.textContaining('inatividade'), findsNothing);
  });

  testWidgets('queda do servidor: sem mesa e sem sala, saldo relido e aviso', (
    t,
  ) async {
    await open(t);
    await push(t, _private(playingFrame(1, tableId: 'tbl_p')));
    transport.autoReply['Resync'] = (_) => <String, dynamic>{
      'ok': false,
      'commandId': 'c',
      'payload': null,
      'error': <String, dynamic>{'code': 'NOT_SEATED', 'message': 'x'},
    };
    server.room = null;
    final walletReply = Completer<RestResponse>();
    server.walletHold = walletReply;
    final before = server.count('/api/wallet');
    await t.runAsync(() => hub.resync('tbl_p'));
    await settle(t);
    // APP-T7-10: aviso só aparece depois que o GET /api/wallet responde.
    expect(server.count('/api/wallet'), greaterThan(before));
    expect(
      find.text(
        'A sala acabou. As fichas que estavam na mesa voltaram ao seu saldo.',
      ),
      findsNothing,
    );
    walletReply.complete(
      const RestResponse(200, <String, dynamic>{'balance': 3150, 'inPlay': 0}),
    );
    server.walletHold = null;
    await settle(t);
    expect(
      find.text(
        'A sala acabou. As fichas que estavam na mesa voltaram ao seu saldo.',
      ),
      findsOneWidget,
    );
  });

  testWidgets('snapshot perdido: a sala pede Resync e abre uma mesa só', (
    t,
  ) async {
    await open(t);
    transport.autoReply['Resync'] = (_) =>
        resyncAckFrame(_private(playingFrame(3, tableId: 'tbl_p')));
    server.room = _room('playing', seated: true);
    await tap(t, 'Amigos');
    await tap(t, 'Jogar com amigos');
    expect(transport.calls('Resync').single.argument['tableId'], 'tbl_p');
    expect(find.byType(TableScreen), findsOneWidget);
  });

  for (final reason in ['broke', 'left']) {
    testWidgets(
      'quem saiu ($reason) não é puxado de volta enquanto o servidor acerta',
      (t) async {
        await open(t);
        await push(t, _private(playingFrame(1, tableId: 'tbl_p')));
        server.room = _room('playing', version: 2, seated: true);
        await push(t, removedFrame(2, tableId: 'tbl_p', reason: reason));
        await t.pump(const Duration(seconds: 2));
        await settle(t);
        expect(find.byType(TableScreen), findsNothing);
        expect(transport.calls('Resync'), isEmpty);
      },
    );
  }

  testWidgets('volta sem rede: a tela oferece tentar de novo', (t) async {
    await open(t);
    await push(t, _private(playingFrame(1, tableId: 'tbl_p')));
    server.offline = true;
    await push(t, removedFrame(2, tableId: 'tbl_p'));
    expect(find.text('Tentar de novo'), findsOneWidget);
    server
      ..offline = false
      ..room = _room('waiting', version: 3);
    await tap(t, 'Tentar de novo');
    expect(find.text('Sala de espera'), findsOneWidget);
    expect(find.textContaining('A sala acabou'), findsNothing);
  });

  testWidgets('convidado salva a conta no Perfil e volta à mesma rodada', (
    t,
  ) async {
    await open(t, withAccount: true);
    Map<String, dynamic> confirming({required bool guest}) => <String, dynamic>{
      ..._room('confirming', version: 5),
      'start': <String, dynamic>{
        'startId': 's1',
        'deadline': 5000000000000,
        'youConfirmed': false,
        'confirmed': <String>[],
      },
      'yourEntry': guest
          ? <String, dynamic>{'code': 'STORE_ACCOUNT_REQUIRED'}
          : null,
    };
    server.room = confirming(guest: true);
    await tap(t, 'Amigos');
    await tap(t, 'Jogar com amigos');
    await tap(t, 'Salvar a conta');
    await t.ensureVisible(find.byKey(kAccountSaveKey));
    await t.tap(find.byKey(kAccountSaveKey));
    await settle(t);
    expect(accountApi.calls.single, startsWith('link:google'));
    server.room = confirming(guest: false);
    await t.binding.handlePopRoute();
    await settle(t);
    expect(find.text('Entrar com 200'), findsOneWidget);
    expect(find.text('Salvar a conta'), findsNothing);
    expect(server.count('/api/rooms/private/start/cancel'), 0);
    expect(server.count('/api/rooms/private/leave'), 0);
  });

  testWidgets('mesa pública continua voltando ao lobby', (t) async {
    await open(t);
    await push(t, playingFrame(1));
    await push(t, removedFrame(2));
    expect(find.text('JOGAR'), findsOneWidget);
    expect(server.count('/api/rooms/private/current'), 0);
  });

  testWidgets(
    'APP-T7-01: queda de mesa pública não vaza para a sala ao voltar de Salvar a conta',
    (t) async {
      await open(t, withAccount: true);
      await push(t, playingFrame(1, tableId: 'tbl_pub'));
      transport.autoReply['Resync'] = (_) => <String, dynamic>{
        'ok': false,
        'commandId': 'c',
        'payload': null,
        'error': <String, dynamic>{'code': 'NOT_SEATED', 'message': 'x'},
      };
      await t.runAsync(() => hub.resync('tbl_pub'));
      await settle(t);
      expect(find.text('Você não está mais nessa mesa.'), findsOneWidget);

      server.room = <String, dynamic>{
        ..._room('waiting', version: 3),
        'yourEntry': <String, dynamic>{'code': 'STORE_ACCOUNT_REQUIRED'},
      };
      await tap(t, 'Amigos');
      await tap(t, 'Jogar com amigos');
      await tap(t, 'Salvar a conta');
      // Sala expira enquanto está no Perfil: ao voltar, não pode mostrar kRoomLost nem aviso antigo.
      server.room = null;
      await t.binding.handlePopRoute();
      await settle(t);
      expect(find.text('Você não está mais nessa mesa.'), findsNothing);
      expect(
        find.text(
          'A sala acabou. As fichas que estavam na mesa voltaram ao seu saldo.',
        ),
        findsNothing,
      );
    },
  );

  testWidgets(
    'APP-T7-01: aviso de AFK da partida privada não vaza ao lobby via Perfil → Loja',
    (t) async {
      await open(t, withAccount: true);
      await push(t, _private(playingFrame(1, tableId: 'tbl_p')));
      server.room = <String, dynamic>{
        ..._room('playing', version: 2, seated: false),
        'yourEntry': <String, dynamic>{'code': 'STORE_ACCOUNT_REQUIRED'},
      };
      await push(t, removedFrame(2, tableId: 'tbl_p', reason: 'afk'));
      expect(find.textContaining('inatividade'), findsOneWidget);
      await tap(t, 'Salvar a conta');
      await tap(t, 'IR PARA A LOJA');
      await t.binding.handlePopRoute();
      await settle(t);
      expect(find.text('JOGAR'), findsOneWidget);
      expect(find.textContaining('inatividade'), findsNothing);
    },
  );

  testWidgets(
    'APP-T7-09: TableSnapshot e PlayerRemoved no mesmo frame voltam à sala',
    (t) async {
      await open(t);
      server.room = _room('waiting', version: 5);
      transport.push(_private(playingFrame(1, tableId: 'tbl_p')));
      transport.push(removedFrame(2, tableId: 'tbl_p'));
      await settle(t);
      expect(find.byType(TableScreen), findsNothing);
      expect(find.text('Sala de espera'), findsOneWidget);
    },
  );

  testWidgets(
    'APP-T7-11: sair da mesa privada com cache match.seated=true não trava a aba Fichas',
    (t) async {
      await open(t, withPurchases: true);
      await push(t, _private(playingFrame(1, tableId: 'tbl_p')));
      server.room = _room('playing', version: 2, seated: true);
      await push(t, removedFrame(2, tableId: 'tbl_p', reason: 'left'));
      // Sai da sala → Amigos → Lobby → Loja → Fichas.
      await t.binding.handlePopRoute();
      await settle(t);
      await t.binding.handlePopRoute();
      await settle(t);
      await tap(t, 'Loja');
      await t.ensureVisible(find.byKey(const Key('shop-tab-chips')));
      await t.tap(find.byKey(const Key('shop-tab-chips')));
      await settle(t);

      expect(purchases!.atTable(), isFalse);
      expect(find.text(kSeatedNotice), findsNothing);
      await t.ensureVisible(find.byKey(const Key('chips-buy-chips_5k')));
      await t.tap(find.byKey(const Key('chips-buy-chips_5k')));
      await settle(t);
      expect(purchaseServer.intentCalls, 1);
    },
  );

  testWidgets(
    'APP-T7-11: sala em cache starting relê GET /current ao abrir a Loja e destrava Fichas',
    (t) async {
      await open(t, withAccount: true, withPurchases: true);
      server.room = <String, dynamic>{
        ..._room('starting', version: 3),
        'yourEntry': <String, dynamic>{'code': 'STORE_ACCOUNT_REQUIRED'},
      };
      await tap(t, 'Amigos');
      await tap(t, 'Jogar com amigos');
      expect(purchases!.atTable(), isTrue);

      // Vai da sala → Perfil → Loja enquanto o servidor ainda está respondendo GET /current.
      await tap(t, 'Salvar a conta');
      final roomRead = Completer<RestResponse>();
      server.currentHold = roomRead;
      final readsBefore = server.count('/api/rooms/private/current');
      await tap(t, 'IR PARA A LOJA');
      expect(
        server.count('/api/rooms/private/current'),
        greaterThan(readsBefore),
      );

      // Enquanto GET /current não volta, a aba Fichas mantém a trava de starting.
      await t.ensureVisible(find.byKey(const Key('shop-tab-chips')));
      await t.tap(find.byKey(const Key('shop-tab-chips')));
      await settle(t);
      expect(purchases!.atTable(), isTrue);
      expect(find.text(kSeatedNotice), findsOneWidget);

      // Quando GET /current confirma volta a waiting, a aba Fichas destrava na hora.
      server.currentHold = null;
      roomRead.complete(RestResponse(200, _room('waiting', version: 4)));
      await settle(t);
      expect(purchases!.atTable(), isFalse);
      expect(find.text(kSeatedNotice), findsNothing);
      await t.ensureVisible(find.byKey(const Key('chips-buy-chips_5k')));
      await t.tap(find.byKey(const Key('chips-buy-chips_5k')));
      await settle(t);
      expect(purchaseServer.intentCalls, 1);
    },
  );

  testWidgets(
    'APP-T7-11: sala em starting mantém trava na Loja se GET /current falhar com 429',
    (t) async {
      await open(t, withAccount: true, withPurchases: true);
      server.room = <String, dynamic>{
        ..._room('starting', version: 3),
        'yourEntry': <String, dynamic>{'code': 'STORE_ACCOUNT_REQUIRED'},
      };
      await tap(t, 'Amigos');
      await tap(t, 'Jogar com amigos');
      await tap(t, 'Salvar a conta');
      server.currentErrorStatus = 429;
      await tap(t, 'IR PARA A LOJA');
      await t.ensureVisible(find.byKey(const Key('shop-tab-chips')));
      await t.tap(find.byKey(const Key('shop-tab-chips')));
      await settle(t);

      expect(purchases!.atTable(), isTrue);
      expect(find.text(kSeatedNotice), findsOneWidget);
    },
  );
}
