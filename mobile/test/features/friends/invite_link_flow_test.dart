import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/limiar_app.dart';
import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/social/invite_link_platform.dart';
import 'package:limiar/core/social/invite_link_store.dart';
import 'package:limiar/core/social/social_invites.dart';
import 'package:limiar/core/social/social_store.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/table/layout/table_screen.dart';

import '../../support/auth_fakes.dart';
import '../../support/hub_fakes.dart';
import '../../support/social_fakes.dart';
import '../../support/table_harness.dart' show loadAppFonts, useScreen;
import '../lobby/back_button.dart';

const String _site = 'limiar.mastsoft.tech';
const String _friendLink = 'https://$_site/amigo#$kOtherCode';
const String _friendLinkSlash = 'https://$_site/amigo/#$kNewCode';
const String _roomCode1 = 'M4P8W2VN6R';
const String _roomCode2 = 'N5Q9X3WP7S';
const String _roomLink1 = 'https://$_site/sala#$_roomCode1';
const String _roomLink2 = 'https://$_site/sala/#$_roomCode2';

class _FakeLinkPlatform implements InviteLinkPlatform {
  String? _pending;
  void Function()? _listener;

  void queue(String link) => _pending = link;

  void emit(String link) {
    _pending = link;
    _listener?.call();
  }

  @override
  void Function() listen(void Function() onReceived) {
    _listener = onReceived;
    return () {
      if (identical(_listener, onReceived)) _listener = null;
    };
  }

  @override
  Future<String?> takeLink() async {
    final v = _pending;
    _pending = null;
    return v;
  }
}

class _FakeSocialAndRoomServer extends FakeSocialServer {
  Map<String, dynamic> activeRoom() => <String, dynamic>{
    'roomId': 'room-1',
    'yourMemberId': 'm2',
    'version': 1,
    'refreshAfterMs': 5000,
    'blockedPresent': 0,
    'tier': 'rookie',
    'buyIn': 200,
    'link': null,
    'youAreHost': false,
    'fillWithBots': false,
    'minHumans': 4,
    'canStart': false,
    'startBlockedReason': 'NOT_AVAILABLE',
    'expiresAt': DateTime(2027, 1, 1).millisecondsSinceEpoch,
    'members': <Map<String, Object?>>[
      <String, Object?>{
        'memberId': 'm1',
        'nickname': 'Anfitriao',
        'avatarSku': 'avatar_owl',
        'isHost': true,
      },
      <String, Object?>{
        'memberId': 'm2',
        'nickname': 'Corvo',
        'avatarSku': 'avatar_cat',
        'isHost': false,
      },
    ],
  };

  bool roomsEnabled = true;
  int failInvites = 0;
  bool offline = false;
  int currentCalls = 0;
  int invitesCalls = 0;
  int previewCalls = 0;
  int joinCalls = 0;
  int friendRequestCalls = 0;
  Map<String, dynamic>? currentRoom;

  @override
  Future<RestResponse> send(RestRequest r) async {
    if (r.path == '/api/friends/requests' && r.method == 'POST') {
      friendRequestCalls++;
      return super.send(r);
    }
    if (r.path == '/api/invites') {
      invitesCalls++;
      requests.add(r);
      if (!enabled || !roomsEnabled) return const RestResponse(404, null);
      if (failInvites > 0) {
        failInvites--;
        return const RestResponse(500, null);
      }
      return const RestResponse(200, <Object?>[]);
    }
    if (r.path.startsWith('/api/rooms/private')) {
      requests.add(r);
      if (!enabled || !roomsEnabled) return const RestResponse(404, null);
      if (r.path == '/api/rooms/private/current') {
        currentCalls++;
        if (offline) throw const RestNetworkException('offline');
        return currentRoom == null
            ? const RestResponse(404, <String, dynamic>{
                'error': {'code': 'NOT_FOUND'},
              })
            : RestResponse(200, currentRoom);
      }
      if (r.path == '/api/rooms/private/preview') {
        previewCalls++;
        return RestResponse(200, <String, dynamic>{
          'fillWithBots': false,
          'members': 2,
          'expiresAt': DateTime(2027, 1, 1).millisecondsSinceEpoch,
        });
      }
      if (r.path == '/api/rooms/private/leave') {
        currentRoom = null;
        return const RestResponse(204, null);
      }
      if (r.path == '/api/rooms/private/join') {
        joinCalls++;
        currentRoom = activeRoom();
        return RestResponse(200, currentRoom);
      }
    }
    return super.send(r);
  }
}

class _DelayedAgeSource implements AgeSignalSource {
  final Completer<AgeSignal> completer = Completer<AgeSignal>();

  @override
  Future<AgeSignal> check() => completer.future;
}

void main() {
  setUpAll(loadAppFonts);

  late HubClient hub;
  late FakeTransport transport;
  late _FakeSocialAndRoomServer server;
  late _FakeLinkPlatform links;
  late AgeController age;
  late AuthSession session;
  late SocialServices social;

  Future<void> settle(WidgetTester tester) async {
    for (var i = 0; i < 4; i++) {
      await tester.runAsync(() => Future<void>.delayed(Duration.zero));
      await tester.pump(const Duration(milliseconds: 200));
    }
  }

  Future<void> setup(
    WidgetTester tester, {
    bool socialEnabled = true,
    bool roomsEnabled = true,
    AgeSignalSource? ageSource,
    bool signedIn = true,
    String? initialLink,
  }) async {
    await tester.runAsync(() async {
      transport = FakeTransport();
      hub = HubClient(
        transport: transport,
        clock: ServerClock(),
        clockSamplesOnConnect: 0,
      );
      await hub.start();
      server = _FakeSocialAndRoomServer()
        ..enabled = socialEnabled
        ..roomsEnabled = roomsEnabled;
      links = _FakeLinkPlatform();
      if (initialLink != null) links.queue(initialLink);
      age = AgeController(
        source: ageSource ?? const FixedAgeSignalSource(AgeSignal.adult),
      )..start();
      if (ageSource == null) {
        await Future<void>.delayed(Duration.zero);
      }
      session = AuthSession(
        api: FakeAuthApi(),
        store: MemoryTokenStore(
          tokens: signedIn ? fakeTokens(1, expiresAt: 5000000000000) : null,
        ),
        platform: 'android',
        appVersion: '1',
        isOpen: () => age.entered,
      );
      if (signedIn) await session.accessToken();
      social = SocialServices(
        session: session,
        age: age,
        rest: server,
        links: FriendInviteLinks(_site),
      );
    });
    final s = session;
    final a = age;
    final h = hub;
    addTearDown(() async {
      await tester.pumpWidget(const SizedBox.shrink());
      await h.dispose();
      s.dispose();
      a.dispose();
    });
  }

  Future<void> pumpFlow(WidgetTester tester) async {
    useScreen(tester, logical: const Size(390, 844), dpr: 2);
    tester.platformDispatcher.accessibilityFeaturesTestValue =
        const FakeAccessibilityFeatures(disableAnimations: true);
    addTearDown(tester.platformDispatcher.clearAccessibilityFeaturesTestValue);
    await tester.pumpWidget(
      WidgetsApp(
        color: const Color(0xFF000000),
        debugShowCheckedModeBanner: false,
        pageRouteBuilder: <T>(settings, builder) => PageRouteBuilder<T>(
          settings: settings,
          pageBuilder: (context, a, b) => builder(context),
        ),
        home: LobbyFlow(
          hub: hub,
          rest: AuthedRestClient(rest: server, session: session),
          social: social,
          inviteLinks: links,
        ),
      ),
    );
    await settle(tester);
  }

  testWidgets('app fechado com link de amigo abre confirmação sem enviar pedido sozinho', (
    tester,
  ) async {
    await setup(tester, initialLink: _friendLink);
    await pumpFlow(tester);

    expect(find.text('Pedir amizade?'), findsOneWidget);
    expect(find.textContaining('A7Q2M-9XR4T'), findsOneWidget);
    expect(server.friendRequestCalls, 0);

    await tester.tap(find.text('Enviar pedido'));
    await settle(tester);
    expect(server.friendRequestCalls, 1);
  });

  testWidgets('SEC-S1-134: link de sala do sistema só consulta /preview após tocar em Ver sala', (
    tester,
  ) async {
    await setup(tester, initialLink: _roomLink1);
    await pumpFlow(tester);

    // Mostra confirmação com o código e botão "Ver sala", sem chamar /preview nem /join.
    expect(find.text('Confirmar entrada'), findsOneWidget);
    expect(find.text('M4P8W-2VN6R'), findsOneWidget);
    expect(find.text('Ver sala'), findsOneWidget);
    expect(server.previewCalls, 0);
    expect(server.joinCalls, 0);

    // Só ao tocar em "Ver sala" chama /preview, e ainda não entra.
    await tester.tap(find.text('Ver sala'));
    await settle(tester);
    expect(server.previewCalls, 1);
    expect(server.joinCalls, 0);
    expect(find.text('Pessoas na sala: 2'), findsOneWidget);

    await tester.tap(find.text('Aceitar'));
    await settle(tester);
    expect(server.joinCalls, 1);
    expect(find.text('Sala de espera'), findsOneWidget);
  });

  testWidgets('SEC-S1-132: social desligado no /api/me descarta link e não reabre depois', (
    tester,
  ) async {
    await setup(tester, socialEnabled: false, initialLink: _friendLink);
    await pumpFlow(tester);

    expect(find.text('Pedir amizade?'), findsNothing);
    expect(find.text('Amigos'), findsNothing);
    expect(server.socialCalls, isEmpty);
    expect(server.friendRequestCalls, 0);

    // Se o social ligar depois e o lobby recarregar (ex.: voltar de Loja), o link antigo foi descartado.
    server.enabled = true;
    await tester.tap(find.text('Loja'));
    await settle(tester);
    await tester.tap(backButton());
    await settle(tester);
    expect(find.text('Amigos'), findsOneWidget);
    expect(find.text('Pedir amizade?'), findsNothing);
  });

  testWidgets('salas desligadas: link /sala abre app normalmente e nada acontece', (
    tester,
  ) async {
    await setup(
      tester,
      socialEnabled: true,
      roomsEnabled: false,
      initialLink: _roomLink1,
    );
    await pumpFlow(tester);

    expect(find.text('Confirmar entrada'), findsNothing);
    expect(find.text('Sala de espera'), findsNothing);
    expect(find.text('Amigos'), findsOneWidget); // continua no lobby
    expect(server.previewCalls, 0);
    expect(server.joinCalls, 0);
  });

  testWidgets('SEC-S1-133: mesmo link reabre após Agora não', (tester) async {
    await setup(tester, initialLink: _friendLink);
    await pumpFlow(tester);

    expect(find.text('Pedir amizade?'), findsOneWidget);
    await tester.tap(find.text('Agora não'));
    await settle(tester);
    expect(find.text('Pedir amizade?'), findsNothing);

    // Abrir o mesmo link novamente após dispensar funciona.
    links.emit(_friendLink);
    await settle(tester);
    expect(find.text('Pedir amizade?'), findsOneWidget);
  });

  testWidgets('SEC-S1-133: falha ao ler convites não entra em laço infinito e relê no novo toque', (
    tester,
  ) async {
    await setup(tester);
    server.failInvites = 1;
    await pumpFlow(tester);

    links.emit(_roomLink1);
    await settle(tester);
    expect(server.invitesCalls, 1);
    expect(find.text('Confirmar entrada'), findsNothing);

    // Novo toque no mesmo link relê /api/invites e abre a confirmação (sem chamar /preview).
    links.emit(_roomLink1);
    await settle(tester);
    expect(server.invitesCalls, 2);
    expect(find.text('Confirmar entrada'), findsOneWidget);
    expect(server.previewCalls, 0);
  });

  testWidgets('link durante uma partida não tira da mesa; abre só ao voltar ao lobby', (
    tester,
  ) async {
    await setup(tester);
    await pumpFlow(tester);

    // Senta numa mesa pública em andamento.
    transport.push(playingFrame(1));
    await settle(tester);
    expect(find.byType(TableScreen), findsOneWidget);

    // Chega link de amizade durante a partida: não sai da mesa nem envia pedido.
    links.emit(_friendLink);
    await settle(tester);
    expect(find.byType(TableScreen), findsOneWidget);
    expect(find.text('Pedir amizade?'), findsNothing);
    expect(server.friendRequestCalls, 0);

    // Ao sair da mesa e voltar ao lobby, a confirmação aparece.
    transport.push(removedFrame(2));
    await settle(tester);
    expect(find.text('Pedir amizade?'), findsOneWidget);
    expect(server.friendRequestCalls, 0);
  });

  testWidgets('SEC-S1-137: link de amigo não fecha a sala de espera; espera sair dela', (
    tester,
  ) async {
    await setup(tester, initialLink: _roomLink1);
    await pumpFlow(tester);

    await tester.tap(find.text('Ver sala'));
    await settle(tester);
    await tester.tap(find.text('Aceitar'));
    await settle(tester);
    expect(find.text('Sala de espera'), findsOneWidget);

    // Link de amigo chega enquanto o jogador está na sala de espera: não fecha a sala.
    links.emit(_friendLinkSlash);
    await settle(tester);
    expect(find.text('Sala de espera'), findsOneWidget);
    expect(find.text('Pedir amizade?'), findsNothing);
    expect(server.friendRequestCalls, 0);

    // Quando o jogador sai da tela da sala para Amigos, a confirmação aparece.
    await tester.tap(backButton());
    await settle(tester);
    expect(find.text('Pedir amizade?'), findsOneWidget);
    expect(find.textContaining('B8R3N-0YS5V'), findsOneWidget);
    expect(server.friendRequestCalls, 0);
  });

  testWidgets('SEC-S1-143: temporizador de 10 min descarta link pendente sem depender da hora', (
    tester,
  ) async {
    await setup(tester);
    await pumpFlow(tester);

    // Senta numa mesa e recebe link durante a partida.
    transport.push(playingFrame(1));
    await settle(tester);
    expect(find.byType(TableScreen), findsOneWidget);

    links.emit(_friendLink);
    await settle(tester);

    // Passam 10 min no temporizador sem mexer no relógio do sistema: o link vence.
    await tester.pump(kInviteLinkTtl);
    await settle(tester);

    transport.push(removedFrame(2));
    await settle(tester);
    expect(find.text('Pedir amizade?'), findsNothing);
    expect(server.friendRequestCalls, 0);
  });

  testWidgets('SEC-S1-147: link na abertura a frio respeita sala existente', (tester) async {
    await setup(tester, initialLink: _roomLink2);
    server.currentRoom = server.activeRoom();
    await pumpFlow(tester);
    expect(find.text('Amigos'), findsOneWidget);
    expect(find.text('Jogar com amigos'), findsNothing);
    expect(find.text('Sala de espera'), findsNothing);
    expect(find.text('Confirmar entrada'), findsNothing);
    expect(server.previewCalls, 0);
    expect(server.joinCalls, 0);
  });

  for (final newLink in [true, false]) {
    testWidgets('SEC-S1-161: tenta current uma vez após erro, novo link $newLink', (tester) async {
      await setup(tester, initialLink: _roomLink1);
      server.offline = true;
      await pumpFlow(tester);
      expect(server.currentCalls, 1);
      expect(find.text('Confirmar entrada'), findsNothing);
      server.offline = false;
      if (newLink) {
        links.emit(_roomLink2);
      } else {
        await tester.tap(find.text('Loja'));
        await settle(tester);
        await tester.tap(backButton());
      }
      await settle(tester);
      expect(server.currentCalls, 2);
      expect(find.text('Ver sala'), findsOneWidget);
      expect(server.previewCalls, 0);
    });
  }

  for (final gesture in [true, false]) {
    testWidgets('SEC-S1-162: link frio com sala, voltar por gesto $gesture', (tester) async {
      await setup(tester, initialLink: _roomLink2);
      server.currentRoom = server.activeRoom();
      await pumpFlow(tester);
      await tester.tap(find.text('Amigos'));
      await settle(tester);
      await tester.tap(find.text('Jogar com amigos'));
      await settle(tester);
      expect(find.text('Sala de espera'), findsOneWidget);
      for (var i = 0; i < 2; i++) {
        if (gesture) {
          await tester.binding.handlePopRoute();
        } else {
          await tester.tap(backButton());
        }
        await settle(tester);
        expect(find.text('Sala de espera'), findsNothing);
      }
      expect(find.text('Jogar com amigos'), findsNothing);
      expect(find.text('Amigos'), findsOneWidget);
      expect(server.previewCalls, 0);
      expect(server.currentRoom, isNotNull);
    });
  }

  Future<void> pendingRoom(WidgetTester tester) async {
    await setup(tester, initialLink: _roomLink1);
    await pumpFlow(tester);
    await tester.tap(find.text('Ver sala'));
    await settle(tester);
    await tester.tap(find.text('Aceitar'));
    await settle(tester);
    links.emit(_roomLink2);
    await settle(tester);
    expect(find.text('Sala de espera'), findsOneWidget);
  }

  testWidgets('SEC-S1-147: voltar até o lobby com link pendente', (
    tester,
  ) async {
    await pendingRoom(tester);
    await tester.tap(backButton());
    await settle(tester);
    expect(find.text('Jogar com amigos'), findsOneWidget);
    await tester.binding.handlePopRoute();
    await settle(tester);
    expect(find.text('Jogar com amigos'), findsNothing);
    expect(find.text('Sala de espera'), findsNothing);
    expect(server.currentRoom, isNotNull);
    expect(server.previewCalls, 1);
  });

  testWidgets('SEC-S1-148: link de amizade não fecha a sala após falha de rede', (tester) async {
    await pendingRoom(tester);
    server.offline = true;
    await tester.ensureVisible(find.text('Atualizar'));
    await tester.tap(find.text('Atualizar'));
    await settle(tester);
    links.emit(_friendLinkSlash);
    await settle(tester);
    expect(find.text('Sala de espera'), findsOneWidget);
    expect(find.text('Pedir amizade?'), findsNothing);
    expect(server.friendRequestCalls, 0);
  });

  testWidgets('SEC-S1-148: queda de rede não libera link pendente', (
    tester,
  ) async {
    await pendingRoom(tester);
    server.offline = true;
    await tester.ensureVisible(find.text('Atualizar'));
    await tester.tap(find.text('Atualizar'));
    await settle(tester);
    expect(find.text('Confirmar entrada'), findsNothing);
    expect(find.text('Sala de espera'), findsOneWidget);
    server.offline = false;
    server.currentRoom = null;
    await tester.ensureVisible(find.text('Atualizar'));
    await tester.tap(find.text('Atualizar'));
    await settle(tester);
    expect(find.text('Ver sala'), findsOneWidget);
    expect(server.previewCalls, 1);
  });

  testWidgets('SEC-S1-144: link de outra sala não cobre a sala de espera; aparece ao sair', (
    tester,
  ) async {
    await setup(tester, initialLink: _roomLink1);
    await pumpFlow(tester);

    await tester.tap(find.text('Ver sala'));
    await settle(tester);
    await tester.tap(find.text('Aceitar'));
    await settle(tester);
    expect(find.text('Sala de espera'), findsOneWidget);
    expect(server.previewCalls, 1);

    // Link de outra sala chega enquanto o jogador está na sala de espera: não cobre a sala.
    links.emit(_roomLink2);
    await settle(tester);
    expect(find.text('Sala de espera'), findsOneWidget);
    expect(find.text('Confirmar entrada'), findsNothing);
    expect(server.previewCalls, 1);

    // Ao sair da sala de espera, a confirmação do novo link aparece (ainda sem chamar /preview).
    await tester.tap(find.text('Sair da sala'));
    await settle(tester);
    expect(find.text('Confirmar entrada'), findsOneWidget);
    expect(find.text('N5Q9X-3WP7S'), findsOneWidget);
    expect(find.text('Ver sala'), findsOneWidget);
    expect(server.previewCalls, 1);
  });

  testWidgets('SEC-S1-145: dois links seguidos (sala -> sala -> amigo) durante confirmação mostram o último', (
    tester,
  ) async {
    await setup(tester);
    await pumpFlow(tester);

    links.emit(_roomLink1);
    await settle(tester);
    expect(find.text('Confirmar entrada'), findsOneWidget);
    expect(find.text('M4P8W-2VN6R'), findsOneWidget);
    expect(server.previewCalls, 0);

    links.emit(_roomLink2);
    await settle(tester);
    expect(find.text('Confirmar entrada'), findsOneWidget);
    expect(find.text('N5Q9X-3WP7S'), findsOneWidget);
    expect(server.previewCalls, 0);

    // Link de amigo durante a confirmação da sala (ainda fora da sala de espera) mostra "Pedir amizade?".
    links.emit(_friendLinkSlash);
    await settle(tester);
    expect(find.text('Pedir amizade?'), findsOneWidget);
    expect(find.textContaining('B8R3N-0YS5V'), findsOneWidget);
    expect(server.friendRequestCalls, 0);
    expect(server.previewCalls, 0);
    expect(server.joinCalls, 0);
  });

  testWidgets('SEC-S1-136: após troca de conta no LimiarApp, o lobby novo continua ouvindo links', (
    tester,
  ) async {
    final delayed = _DelayedAgeSource();
    await setup(
      tester,
      ageSource: delayed,
      signedIn: false,
      initialLink: _friendLink,
    );
    useScreen(tester, logical: const Size(390, 844), dpr: 2);
    tester.platformDispatcher.accessibilityFeaturesTestValue =
        const FakeAccessibilityFeatures(disableAnimations: true);
    addTearDown(tester.platformDispatcher.clearAccessibilityFeaturesTestValue);

    final messenger =
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    String? nativeLink = _friendLink;
    messenger.setMockMethodCallHandler(
      const MethodChannel('limiar/invite_links'),
      (call) async {
        if (call.method == 'takeLink') {
          final v = nativeLink;
          nativeLink = null;
          return v;
        }
        return null;
      },
    );
    addTearDown(
      () => messenger.setMockMethodCallHandler(
        const MethodChannel('limiar/invite_links'),
        null,
      ),
    );

    await tester.pumpWidget(
      LimiarApp(
        hub: hub,
        auth: session,
        age: age,
        rest: AuthedRestClient(rest: server, session: session),
        social: social,
      ),
    );
    await settle(tester);
    expect(find.text('Pedir amizade?'), findsNothing);

    delayed.completer.complete(AgeSignal.adult);
    await settle(tester);
    await tester.runAsync(() => session.accessToken());
    await settle(tester);
    expect(find.text('Pedir amizade?'), findsOneWidget);

    // Troca de conta recria o lobby, descarta o link pendente e mantém o canal ativo no lobby novo.
    await tester.runAsync(
      () => session.switchTo(
        'user-1',
        (_, _) async =>
            fakeTokens(2, expiresAt: 5000000000000, userId: 'user-2'),
      ),
    );
    await settle(tester);
    expect(find.text('Pedir amizade?'), findsNothing);

    // Um novo link chegando pelo canal nativo depois da troca de conta deve abrir no lobby novo!
    nativeLink = _friendLinkSlash;
    await messenger.handlePlatformMessage(
      'limiar/invite_links',
      const StandardMethodCodec().encodeMethodCall(const MethodCall('received')),
      (_) {},
    );
    await settle(tester);
    expect(find.text('Pedir amizade?'), findsOneWidget);
    expect(find.textContaining('B8R3N-0YS5V'), findsOneWidget);
  });
}
