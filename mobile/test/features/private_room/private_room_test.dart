import 'dart:async';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/rendering.dart';
import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/store_platform.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/push/push_store.dart';
import 'package:limiar/core/social/account_scope.dart';
import 'package:limiar/core/social/room_links.dart';
import 'package:limiar/core/social/room_store.dart';
import 'package:limiar/core/social/social_store.dart';
import 'package:limiar/features/friends/friends_screen.dart';
import 'package:limiar/features/friends/friends_parts.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/clareira.dart' show DigitText;
import 'package:limiar/features/lobby/lobby_screen.dart';
import 'package:limiar/features/private_room/private_room.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/wallet_store.dart';
import 'package:limiar/features/table/layout/table_clock.dart';

import '../../support/social_fakes.dart';
import '../../support/room_fakes.dart';
import '../../support/table_harness.dart'
    show loadAppFonts, settleImages, useScreen;

const _shots = String.fromEnvironment('ROOM_SHOTS');
const room = '/api/rooms/private';
const code = 'K7Q2M9XR4T';
const waiting = {
  'roomId': 'r',
  'yourMemberId': 'm1',
  'version': 1,
  'refreshAfterMs': 5000,
  'blockedPresent': 0,
  'tier': 'rookie',
  'buyIn': 200,
  'link': null,
  'youAreHost': true,
  'fillWithBots': false,
  'minHumans': 4,
  'canStart': false,
  'startBlockedReason': 'NOT_AVAILABLE',
  'expiresAt': 123,
  'members': [
    {
      'memberId': 'm1',
      'nickname': 'Corvo',
      'avatarSku': 'avatar_owl',
      'isHost': true,
    },
    {
      'memberId': 'm2',
      'nickname': 'Luna',
      'avatarSku': 'avatar_cat',
      'isHost': false,
    },
  ],
};
void main() {
  setUpAll(loadAppFonts);
  late AccountRig rig;
  late ScriptedRest rest;
  late SocialServices social;
  late FakePushPlatform platform;
  String? shared;
  int serverNow = 0;
  ServerClock? customClock;
  String? blocker;
  int saves = 0;
  StoreProvider provider = StoreProvider.google;
  late WalletStore wallet;
  setUp(() async {
    rig = AccountRig();
    await rig.enter();
    social = await readySocial(FakeSocialServer()..friends.removeLast());
    platform = FakePushPlatform();
    rest = rig.rest;
    serverNow = 1000000;
    customClock = null;
    blocker = null;
    saves = 0;
    provider = StoreProvider.google;
    rest.defaults['GET /api/wallet'] = const RestResponse(200, {
      'balance': 3150,
      'inPlay': 0,
    });
    wallet = WalletStore(
      api: ProfileApi(AuthedRestClient(rest: rest, session: rig.session)),
    );
    rest.defaults['GET $room/current'] = refusal(404, 'NOT_FOUND');
  });
  tearDown(() {
    rig.dispose();
    social.session.dispose();
    social.age.dispose();
  });
  Future<void> tap(WidgetTester t, String label) async {
    final f = find.text(label).first;
    await t.ensureVisible(f);
    await t.pumpAndSettle();
    await t.tap(f);
    await t.pumpAndSettle();
  }

  Future<void> open(
    WidgetTester t, {
    Size? size,
    double? scale,
    bool small = false,
    bool push = false,
    bool enter = true,
    bool resume = true,
  }) async {
    if (resume) {
      t.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
    }
    useScreen(
      t,
      logical: size ?? (small ? const Size(320, 568) : const Size(390, 844)),
      dpr: 2,
      textScale: scale ?? (small ? 1.5 : 1),
    );
    t.platformDispatcher.accessibilityFeaturesTestValue =
        const FakeAccessibilityFeatures(disableAnimations: true);
    addTearDown(t.platformDispatcher.clearAccessibilityFeaturesTestValue);
    await t.pumpWidget(
      RepaintBoundary(
        key: const Key('shot'),
        child: ProviderScope(
          overrides: [
            socialServicesProvider.overrideWithValue(social),
            serverClockProvider.overrideWithValue(
              customClock ?? ServerClock(localNow: () => serverNow),
            ),
            roomEntryAccessProvider.overrideWithValue(
              RoomEntryAccess(
                wallet: wallet,
                blocker: () => blocker,
                provider: provider,
                onSaveAccount: () => saves++,
              ),
            ),
            roomServicesProvider.overrideWithValue(
              RoomServices(
                account: rig.scope,
                links: RoomInviteLinks('limiar.example'),
              ),
            ),
            if (push)
              pushServicesProvider.overrideWithValue(
                PushServices(
                  account: rig.scope,
                  platform: platform,
                  os: 'android',
                ),
              ),
          ],
          child: WidgetsApp(
            color: const Color(0xff000000),
            debugShowCheckedModeBanner: false,
            pageRouteBuilder: <T>(settings, builder) => PageRouteBuilder<T>(
              settings: settings,
              pageBuilder: (context, a, b) => builder(context),
            ),
            home: FriendsScreen(
              nickname: 'Corvo',
              onBack: () {},
              onProfile: () {},
              share: (text) async {
                shared = text;
                return true;
              },
            ),
          ),
        ),
      ),
    );
    await t.pumpAndSettle();
    if (enter) await tap(t, 'Jogar com amigos');
  }

  Future<void> shot(WidgetTester tester, String name) async {
    await settleImages(tester);
    expect(tester.takeException(), isNull);
    if (_shots.isEmpty) return;
    await tester.runAsync(() async {
      final box = tester.renderObject<RenderRepaintBoundary>(
        find.byKey(const Key('shot')),
      );
      final image = await box.toImage(pixelRatio: 2);
      final png = await image.toByteData(format: ui.ImageByteFormat.png);
      File('$_shots/$name.png').writeAsBytesSync(png!.buffer.asUint8List());
    });
  }

  RestResponse snapshot(Map<String, Object?> changes) =>
      RestResponse(200, {...waiting, ...changes});

  testWidgets('participante pode moderar outro participante, nunca a si', (
    t,
  ) async {
    rest.defaults['GET $room/current'] = snapshot({
      'yourMemberId': 'm3',
      'youAreHost': false,
      'members': [
        ...waiting['members']! as List<Object?>,
        {'memberId': 'm3', 'nickname': 'Luna', 'isHost': false},
      ],
    });
    await open(t);
    expect(find.byType(OptionsButton), findsNWidgets(2));
    await t.tap(find.byType(OptionsButton).last);
    await t.pumpAndSettle();
    expect(find.text('Tirar da sala'), findsNothing);
    expect(find.text('Bloquear'), findsOneWidget);
    expect(find.text('Denunciar'), findsOneWidget);
  });

  for (final size in [
    const Size(320, 568),
    const Size(360, 800),
    const Size(768, 1024),
  ]) {
    for (final scale in [1.0, 1.3]) {
      final suffix = '${size.width.toInt()}_${scale.toStringAsFixed(1)}';
      testWidgets(
        '503 distingue ocupação temporária e limite de salas $suffix',
        (t) async {
          rest.on('POST $room', refusal(503, 'ROOM_BUSY'));
          rest.on('POST $room', refusal(503, 'ROOMS_FULL'));
          await open(t, size: size, scale: scale);
          await tap(t, 'Criar e convidar');
          await shot(t, 'ocupada_$suffix');
          expect(find.text('Sala ocupada. Tente de novo.'), findsOneWidget);
          await tap(t, 'Criar e convidar');
          await shot(t, 'lotacao_$suffix');
          expect(find.textContaining('Todas as salas'), findsOneWidget);
          expect(rest.to('POST $room'), hasLength(2));
        },
      );

      testWidgets('sala do servidor e link do anfitrião $suffix', (t) async {
        rest.defaults['GET $room/current'] = snapshot({
          'blockedPresent': 1,
          'link': {'code': code, 'expiresAt': 999},
        });
        await open(t, size: size, scale: scale);
        expect(find.text('Você · Anfitrião'), findsOneWidget);
        expect(find.textContaining('você bloqueou'), findsOneWidget);
        await shot(t, 'sala_$suffix');
        await tap(t, 'Ver link');
        expect(find.byType(FriendQr), findsOneWidget);
        await shot(t, 'link_$suffix');
        rest.defaults['GET $room/current'] = snapshot({
          'version': 2,
          'youAreHost': false,
          'yourMemberId': 'm2',
        });
        await t.pump(const Duration(seconds: 5));
        await t.pumpAndSettle();
        expect(find.byType(FriendQr), findsNothing);
        expect(find.text('Você'), findsOneWidget);
        expect(find.text('Ver link'), findsNothing);
        await shot(t, 'participante_$suffix');
        rest.on('GET $room/current', noNetwork);
        await t.pump(const Duration(seconds: 5));
        await t.pumpAndSettle();
        expect(find.textContaining('Sem conexão'), findsOneWidget);
        await shot(t, 'sem-rede_$suffix');
        expect(rest.requests.every((r) => r.method == 'GET'), isTrue);
      });
    }
  }

  testWidgets('mesma versão atualiza bloqueados, nick e avatar', (t) async {
    const current = 'GET $room/current';
    rest.on(current, const RestResponse(200, waiting));
    rest.on(
      current,
      snapshot({
        'blockedPresent': 1,
        'members': [
          (waiting['members']! as List<Object?>).first,
          {
            'memberId': 'm2',
            'nickname': 'Sol',
            'avatarSku': 'avatar_owl',
            'isHost': false,
          },
        ],
      }),
    );
    await open(t);
    expect(find.text('Luna'), findsOneWidget);
    expect(find.textContaining('você bloqueou'), findsNothing);
    await t.pump(const Duration(seconds: 5));
    await t.pumpAndSettle();
    expect(find.textContaining('você bloqueou'), findsOneWidget);
    expect(find.text('Luna'), findsNothing);
    expect(
      t.widget<PersonRow>(find.widgetWithText(PersonRow, 'Sol')).avatarSku,
      'avatar_owl',
    );
  });

  const currentRoute = 'GET $room/current';
  for (final (wire, seconds) in [(1, 2), (1 << 54, 60), (86400000, 60)]) {
    testWidgets('SEC-S1-158: agenda $wire em $seconds segundos', (t) async {
      rest.defaults[currentRoute] = snapshot({'refreshAfterMs': wire});
      await open(t);
      await t.pump(Duration(seconds: seconds - 1));
      expect(rest.to(currentRoute), hasLength(1));
      await t.pump(const Duration(seconds: 1));
      expect(rest.to(currentRoute), hasLength(2));
    });
  }

  testWidgets('SEC-S1-160: primeiro quadro sem estado de ciclo de vida', (
    t,
  ) async {
    expect(t.binding.lifecycleState, isNull);
    rest.defaults[currentRoute] = const RestResponse(200, waiting);
    await open(t, resume: false);
    expect(find.text('Sala de espera'), findsOneWidget);
    await t.pump(const Duration(seconds: 5));
    expect(rest.to(currentRoute), hasLength(2));
  });

  testWidgets('SEC-S1-159: 429 contínuo respeita 60 s mesmo ao retomar', (
    t,
  ) async {
    rest.on(currentRoute, const RestResponse(200, waiting));
    rest.defaults[currentRoute] = refusal(429, 'RATE_LIMITED');
    await open(t);
    await t.pump(const Duration(seconds: 5));
    expect(rest.to(currentRoute), hasLength(2));
    t.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
    await t.pump(const Duration(seconds: 20));
    t.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
    await t.pump(const Duration(seconds: 39));
    expect(rest.to(currentRoute), hasLength(2));
    await t.pump(const Duration(seconds: 1));
    expect(rest.to(currentRoute), hasLength(3));
    await t.pump(const Duration(seconds: 59));
    expect(rest.to(currentRoute), hasLength(3));
    await tap(t, 'Atualizar');
    expect(rest.to(currentRoute), hasLength(4));
  });

  testWidgets('SEC-S1-159: sessão indisponível pausa até atualizar no toque', (
    t,
  ) async {
    rest.defaults[currentRoute] = const RestResponse(200, waiting);
    await open(t);
    final unavailable = Completer<RestResponse>();
    rest.on(currentRoute, unavailable.future);
    await t.pump(const Duration(seconds: 5));
    unavailable.completeError(
      const CallException(CallFailure.sessionUnavailable),
    );
    await t.pumpAndSettle();
    await t.pump(const Duration(minutes: 2));
    expect(rest.to(currentRoute), hasLength(2));
    await tap(t, 'Atualizar');
    expect(rest.to(currentRoute), hasLength(3));
  });

  testWidgets('SEC-S1-159: 500 dobra até 60 s e sucesso restaura o intervalo', (
    t,
  ) async {
    rest.on(currentRoute, const RestResponse(200, waiting));
    for (var i = 0; i < 5; i++) {
      rest.on(currentRoute, refusal(500, 'ERROR'));
    }
    rest.defaults[currentRoute] = const RestResponse(200, waiting);
    await open(t);
    var calls = 1;
    for (final seconds in [5, 10, 20, 40, 60, 60, 5]) {
      await t.pump(Duration(seconds: seconds - 1));
      expect(rest.to(currentRoute), hasLength(calls));
      await t.pump(const Duration(seconds: 1));
      expect(rest.to(currentRoute), hasLength(++calls));
    }
  });

  for (final action in ['Bloquear', 'Denunciar', 'Tirar da sala']) {
    testWidgets('SEC-S1-162: $action preserva alvo após reordenação', (
      t,
    ) async {
      final people = [
        ...waiting['members']! as List<Object?>,
        {'memberId': 'm3', 'nickname': 'Sol', 'isHost': false},
      ];
      rest.on(currentRoute, snapshot({'members': people}));
      rest.defaults[currentRoute] = snapshot({
        'version': 2,
        'members': people.reversed.toList(),
      });
      final (route, confirm) = switch (action) {
        'Bloquear' => ('POST /api/friends/blocks', 'Bloquear'),
        'Denunciar' => ('POST /api/friends/reports', 'Assédio'),
        _ => ('POST $room/kick', 'Tirar'),
      };
      rest.on(route, const RestResponse(204, null));
      await open(t);
      await t.tap(find.byType(OptionsButton).last);
      await t.pumpAndSettle();
      await t.pump(const Duration(seconds: 5));
      await t.pumpAndSettle();
      expect(rest.to(currentRoute), hasLength(2));
      await tap(t, action);
      await tap(t, confirm);
      expect(
        (rest.to(route).single.body! as Map<String, dynamic>)['memberId'],
        'm3',
      );
    });
  }

  testWidgets('intervalo do servidor, sem sobreposição, pausa e volta', (
    t,
  ) async {
    const route = 'GET $room/current';
    final slow = Completer<RestResponse>();
    final data = snapshot({'refreshAfterMs': 3000});
    rest.defaults[route] = data;
    rest.on(route, data);
    rest.on(route, slow.future);
    await open(t);
    await t.pump(const Duration(seconds: 2));
    expect(rest.to(route), hasLength(1));
    await t.pump(const Duration(seconds: 1));
    expect(rest.to(route), hasLength(2));
    await t.pump(const Duration(seconds: 12));
    expect(rest.to(route), hasLength(2));
    slow.complete(data);
    await t.pumpAndSettle();
    t.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
    await t.pump(const Duration(seconds: 15));
    expect(rest.to(route), hasLength(2));
    t.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
    await t.pumpAndSettle();
    expect(rest.to(route), hasLength(3));
    await t.binding.handlePopRoute();
    await t.pumpAndSettle();
    await t.pump(const Duration(seconds: 15));
    expect(rest.to(route), hasLength(3));
  });

  testWidgets('trocar de conta encerra a atualização da sala', (t) async {
    rest.defaults['GET $room/current'] = const RestResponse(200, waiting);
    await open(t);
    await t.runAsync(rig.switchAccount);
    await t.pumpAndSettle();
    await t.pump(const Duration(seconds: 12));
    expect(rest.to('GET $room/current'), hasLength(1));
    expect(find.text('Sala de espera'), findsNothing);
  });

  for (final small in [false, true]) {
    testWidgets('criar, compartilhar e esperar, compacta $small', (t) async {
      rest.on('POST $room', const RestResponse(201, waiting));
      rest.on(
        'POST $room/link',
        const RestResponse(200, {'code': code, 'expiresAt': 123}),
      );
      await open(t, small: small);
      final suffix = small ? '_320_1_5' : '';
      await shot(t, 'entrada$suffix');
      await tap(t, 'Criar e convidar');
      expect(rest.to('POST $room').single.body, {'fillWithBots': false});
      expect(
        t.widget<FriendQr>(find.byType(FriendQr)).data,
        'https://limiar.example/sala#$code',
      );
      await shot(t, 'qr$suffix');
      await tap(t, 'Compartilhar');
      expect(shared, contains('/sala#$code'));
      await tap(t, 'Sala de espera');
      expect(
        t
            .widget<LobbyButton>(find.widgetWithText(LobbyButton, 'Começar'))
            .onTap,
        isNull,
      );
      await shot(t, 'espera$suffix');
      expect(find.byType(OptionsButton), findsOneWidget);
      await t.ensureVisible(find.byType(OptionsButton));
      await t.tap(find.byType(OptionsButton));
      await t.pumpAndSettle();
      await shot(t, 'moderacao$suffix');
      await tap(t, 'Tirar da sala');
      rest.on('POST $room/kick', const RestResponse(204, null));
      await tap(t, 'Tirar');
      expect(rest.to('POST $room/kick').single.body, {'memberId': 'm2'});
    });
  }
  testWidgets('código, bots e confirmação de bloqueio', (t) async {
    rest.on(
      'POST $room/preview',
      const RestResponse(200, {
        'fillWithBots': true,
        'members': 2,
        'expiresAt': 123,
      }),
    );
    rest.on('POST $room/join', refusal(409, 'BLOCKED_PRESENT'));
    rest.on('POST $room/join', refusal(409, 'ROOM_FULL'));
    await open(t);
    await tap(t, 'Entrar com código');
    await t.enterText(find.byType(EditableText), code);
    await tap(t, 'Ver sala');
    expect(rest.to('POST $room/join'), isEmpty);
    expect(
      find.text(
        'A mesa será completada com bots, que usam apelidos comuns como os dos jogadores.',
      ),
      findsOneWidget,
    );
    await shot(t, 'confirmar');
    await tap(t, 'Aceitar');
    await shot(t, 'bloqueado');
    await tap(t, 'Entrar mesmo assim');
    expect(
      rest
          .to('POST $room/join')
          .map((r) => (r.body! as Map<String, dynamic>)['confirmBlocked']),
      [false, true],
    );
    expect(find.text('A sala está cheia.'), findsOneWidget);
  });
  for (final antes in [true, false]) {
    testWidgets('QR lido enquanto a sala relê não se perde, relida '
        '${antes ? 'antes' : 'depois'} da leitura', (t) async {
      const channel = MethodChannel('limiar/invite_qr');
      final messenger = t.binding.defaultBinaryMessenger;
      final scan = Completer<String?>();
      messenger.setMockMethodCallHandler(channel, (_) => scan.future);
      addTearDown(() => messenger.setMockMethodCallHandler(channel, null));
      rest.on(
        'POST $room/preview',
        const RestResponse(200, {
          'fillWithBots': true,
          'members': 2,
          'expiresAt': 123,
        }),
      );
      await open(t);
      await tap(t, 'Entrar com código');
      await tap(t, 'Ler QR');

      // o aviso de permissão (Android) e a tela do leitor (iOS) tiram e devolvem o foco
      final current = Completer<RestResponse>();
      rest.on('GET $room/current', current.future);
      final reads = rest.to('GET $room/current').length;
      t.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
      t.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
      await t.pumpAndSettle();
      expect(rest.to('GET $room/current'), hasLength(reads + 1));
      expect(find.text('Ler QR'), findsOneWidget);

      void relida() => current.complete(refusal(404, 'NOT_FOUND'));
      if (antes) {
        relida();
        await t.pumpAndSettle();
      }
      scan.complete('https://limiar.example/sala#$code');
      await t.pumpAndSettle();
      if (!antes) {
        expect(rest.to('POST $room/preview'), isEmpty);
        relida();
        await t.pumpAndSettle();
      }

      expect(rest.to('POST $room/preview').single.body, {'code': code});
      expect(find.text('Aceitar'), findsOneWidget);
      expect(rest.to('POST $room/join'), isEmpty);
    });
  }
  testWidgets('sala desligada', (t) async {
    rest.defaults['GET /api/invites'] = const RestResponse(404, null);
    await open(t, enter: false);
    expect(find.text('Jogar com amigos'), findsNothing);
    expect(rest.to('GET $room/current'), isEmpty);
  });
  testWidgets('suspensão e bots por escolha', (t) async {
    rest.on('POST $room', refusal(403, 'SOCIAL_SUSPENDED'));
    await open(t);
    await tap(t, 'Completar com bots');
    await tap(t, 'Criar e convidar');
    expect(rest.to('POST $room').single.body, {'fillWithBots': true});
    expect(find.textContaining('suspensos'), findsOneWidget);
  });
  testWidgets('convite recebido vencido', (t) async {
    rest.defaults['GET /api/invites'] = const RestResponse(200, [
      {
        'inviteId': 'i',
        'hostNickname': 'Luna',
        'avatarSku': 'avatar_cat',
        'fillWithBots': false,
        'expiresAt': 99,
      },
    ]);
    rest.on('POST /api/invites/accept', refusal(404, 'NOT_FOUND'));
    await open(t);
    await tap(t, 'Ver convite');
    expect(rest.to('POST /api/invites/accept'), isEmpty);
    await shot(t, 'convite');
    await tap(t, 'Aceitar');
    expect(find.text('Este convite acabou.'), findsOneWidget);
  });
  testWidgets('preferências sem permissão automática', (t) async {
    rest.defaults['GET /api/me/push'] = const RestResponse(200, {
      'invitesEnabled': false,
      'showNickname': true,
    });
    rest.defaults['PUT /api/me/push/invites'] = const RestResponse(204, null);
    rest.defaults['PUT /api/me/push'] = const RestResponse(204, null);
    await open(t, push: true);
    await tap(t, 'Opções de convites');
    await tap(t, 'Esconder o nick na notificação');
    expect(rest.to('PUT /api/me/push'), isEmpty);
    await tap(t, 'Avisar de convites');
    expect(rest.to('PUT /api/me/push/invites').last.body, {
      'invitesEnabled': true,
      'showNickname': false,
    });
    await shot(t, 'opcoes');
  });

  testWidgets('convida após confirmar, sem expor a entrega', (t) async {
    rest.on('POST $room', const RestResponse(201, waiting));
    rest.on('POST $room/invites', const RestResponse(202, {'status': 'sent'}));
    await open(t);
    await tap(t, 'Convidar');
    expect(rest.to('POST $room'), isEmpty);
    await shot(t, 'enviar');
    await tap(t, 'Enviar convite');
    expect(rest.to('POST $room/invites').single.body, {'friendId': 'f1'});
    expect(find.text('Convite enviado.'), findsOneWidget);
  });
  for (final block in [true, false]) {
    testWidgets('moderação por memberId, bloquear $block', (t) async {
      rest.defaults['GET $room/current'] = const RestResponse(200, waiting);
      final route = block
          ? 'POST /api/friends/blocks'
          : 'POST /api/friends/reports';
      rest.on(route, const RestResponse(204, null));
      await open(t);
      await t.tap(find.byType(OptionsButton));
      await t.pumpAndSettle();
      await tap(t, block ? 'Bloquear' : 'Denunciar');
      await tap(t, block ? 'Bloquear' : 'Assédio');
      expect(
        (rest.to(route).single.body! as Map<String, dynamic>)['memberId'],
        'm2',
      );
    });
  }
  testWidgets('falha de consulta e nova tentativa', (t) async {
    rest.on('GET $room/current', noNetwork);
    await open(t);
    expect(find.textContaining('Sem conexão'), findsOneWidget);
    await tap(t, 'Tentar de novo');
    expect(find.text('Criar e convidar'), findsOneWidget);
  });

  group('partida com fichas (PRV-27)', () {
    const start = 'POST $room/start';
    const confirm = 'POST $room/start/confirm';
    const cancel = 'POST $room/start/cancel';
    Map<String, Object?> phase(
      String phase, {
      int version = 2,
      bool host = true,
      bool bots = false,
      bool canStart = false,
      String? blocked = 'MATCH_IN_PROGRESS',
      Map<String, Object?>? start,
      bool? seated,
      (String, int, int?)? notice,
      Map<String, Object?>? yourEntry,
    }) => {
      'yourEntry': yourEntry,
      ...waiting,
      'version': version,
      'refreshAfterMs': 2000,
      'yourMemberId': host ? 'm1' : 'm2',
      'youAreHost': host,
      'fillWithBots': bots,
      'canStart': canStart,
      'startBlockedReason': canStart ? null : blocked,
      'phase': phase,
      'start': start,
      'match': seated == null ? null : {'tableId': 't1', 'seated': seated},
      'notice': notice == null
          ? null
          : {
              'code': notice.$1,
              'version': notice.$2,
              if (notice.$3 != null) 'returned': notice.$3,
            },
    };
    Map<String, Object?> round({
      bool you = false,
      String id = 's1',
      List<String> confirmed = const ['m1'],
    }) => {
      'startId': id,
      'deadline': 1000000 + 25000,
      'youConfirmed': you,
      'confirmed': confirmed,
    };
    void current(Map<String, Object?> json) =>
        rest.defaults['GET $room/current'] = RestResponse(200, json);
    Map<String, Object?> ready({int version = 1, bool bots = false}) =>
        phase('waiting', version: version, canStart: true, bots: bots);
    Future<void> poll(WidgetTester t) async {
      await t.pump(const Duration(seconds: 2));
      await t.pumpAndSettle();
    }

    for (final size in const [
      Size(320, 568),
      Size(360, 800),
      Size(768, 1024),
    ]) {
      for (final scale in [1.0, 1.3]) {
        final suffix = '${size.width.toInt()}_${scale.toStringAsFixed(1)}';
        testWidgets('fluxo do anfitrião até o fim $suffix', (t) async {
          current(ready(bots: true));
          await open(t, size: size, scale: scale);
          await shot(t, '1-sala_$suffix');
          await tap(t, 'Começar');
          expect(find.text('200 fichas saem do seu saldo'), findsOneWidget);
          expect(find.text('Seu saldo: 3.150 fichas'), findsOneWidget);
          expect(find.text('Quem joga: você, Luna'), findsOneWidget);
          expect(find.textContaining('completada com bots'), findsOneWidget);
          expect(rest.to(start), isEmpty);
          await shot(t, '2-confirmar_$suffix');

          final opened = phase(
            'confirming',
            bots: true,
            start: round(you: true),
          );
          rest.on(start, RestResponse(200, opened));
          current(opened);
          await tap(t, 'Entrar com 200');
          expect(rest.to(start).single.body, {'version': 1});
          expect(find.text('Você · Confirmou'), findsOneWidget);
          expect(find.text('Aguardando'), findsOneWidget);
          expect(find.text('Faltam 25 segundos.'), findsOneWidget);
          expect(
            find.text('Nenhuma ficha saiu do seu saldo ainda.'),
            findsOneWidget,
          );
          await shot(t, '3-espera_$suffix');
          serverNow += 24000;
          await t.pump(const Duration(seconds: 1));
          expect(find.text('Falta 1 segundo.'), findsOneWidget);

          current(
            phase('starting', start: round(you: true, confirmed: ['m1', 'm2'])),
          );
          await poll(t);
          expect(find.text('Começando a partida...'), findsOneWidget);
          expect(find.text('Cancelar para todos'), findsNothing);
          await shot(t, '4-comecando_$suffix');

          current(phase('playing', version: 3, seated: false));
          await poll(t);
          expect(find.textContaining('jogar a próxima'), findsOneWidget);
          expect(find.text('Convidar amigos'), findsNothing);
          expect(find.text('Criar link'), findsNothing);
          expect(find.text('Completar com bots'), findsNothing);
          await shot(t, '5-em-andamento_$suffix');

          current(
            phase(
              'waiting',
              version: 4,
              blocked: 'NOT_ENOUGH_PEOPLE',
              notice: ('MATCH_FEW_PEOPLE', 4, 300),
            ),
          );
          await poll(t);
          expect(find.text('Fim da partida'), findsOneWidget);
          expect(find.text('300 fichas voltaram ao seu saldo'), findsOneWidget);
          await shot(t, '6-fim_$suffix');
          await tap(t, 'Entendi');
          await poll(t);
          expect(find.text('Fim da partida'), findsNothing);
          expect(find.text('Faltam pessoas para começar.'), findsOneWidget);
        });
      }
    }

    testWidgets('convidado: a janela abre só na sala e confirma a rodada', (
      t,
    ) async {
      current(phase('confirming', host: false, start: round()));
      await open(t, enter: false);
      expect(find.text('Entrar com 200'), findsNothing);
      await tap(t, 'Jogar com amigos');
      expect(find.text('Entrar com 200'), findsOneWidget);
      expect(rest.to(confirm), isEmpty);
      rest.on(
        confirm,
        RestResponse(
          200,
          phase('starting', host: false, start: round(you: true)),
        ),
      );
      await tap(t, 'Entrar com 200');
      expect(rest.to(confirm).single.body, {'startId': 's1'});
      expect(find.text('Começando a partida...'), findsOneWidget);
    });

    testWidgets('voltar na rodada sai da tela sem cancelar por ninguém', (
      t,
    ) async {
      current(phase('confirming', host: false, start: round()));
      await open(t);
      await t.binding.handlePopRoute();
      await t.pumpAndSettle();
      expect(find.text('Jogar com amigos'), findsOneWidget);
      expect(rest.to(cancel), isEmpty);
    });

    testWidgets('voltar antes de enviar fecha só a janela', (t) async {
      current(ready());
      await open(t);
      await tap(t, 'Começar');
      await t.binding.handlePopRoute();
      await t.pumpAndSettle();
      expect(find.text('Começar'), findsOneWidget);
      expect(rest.to(start), isEmpty);
    });

    testWidgets('"Agora não" do convidado encerra a rodada para todos', (
      t,
    ) async {
      current(phase('confirming', host: false, start: round()));
      await open(t);
      rest.on(cancel, const RestResponse(204, null));
      current(
        phase(
          'waiting',
          version: 3,
          host: false,
          notice: ('START_DECLINED', 3, null),
        ),
      );
      await tap(t, 'Agora não');
      expect(rest.to(cancel).single.body, {'startId': 's1'});
      expect(
        find.text('Alguém não quis entrar agora. Ninguém pagou.'),
        findsOneWidget,
      );
    });

    testWidgets('a sala mudou com a janela aberta: fecha e não envia', (
      t,
    ) async {
      current(ready());
      await open(t);
      await tap(t, 'Começar');
      current(ready(version: 2));
      await poll(t);
      expect(find.text('Entrar com 200'), findsNothing);
      expect(find.textContaining('A sala mudou'), findsOneWidget);
      expect(rest.to(start), isEmpty);
    });

    testWidgets('ack perdido: a releitura mostra a rodada já aberta', (
      t,
    ) async {
      current(ready());
      await open(t);
      await tap(t, 'Começar');
      rest.on(start, noNetwork);
      await tap(t, 'Entrar com 200');
      expect(find.textContaining('Sem conexão'), findsOneWidget);
      current(phase('confirming', start: round(you: true)));
      await poll(t);
      expect(find.text('Esperando as confirmações'), findsOneWidget);
      expect(find.textContaining('A sala mudou'), findsNothing);
    });

    for (final (status, code, text, open_) in [
      (503, 'ROOM_BUSY', 'Sala ocupada. Tente de novo.', true),
      (
        402,
        'INSUFFICIENT_BALANCE',
        'Você não tem 200 fichas para entrar.',
        true,
      ),
      (
        403,
        'ENTRY_NOT_ALLOWED',
        'Sua conta não pode entrar numa partida privada agora.',
        true,
      ),
      (409, 'SEATED', 'Você já está em outra mesa ou na fila.', true),
      (409, 'START_OVER', 'A sala mudou. Confirmem de novo.', false),
    ]) {
      testWidgets('recusa $code', (t) async {
        current(phase('confirming', host: false, start: round()));
        await open(t);
        rest.on(confirm, refusal(status, code));
        if (!open_) current(phase('waiting', version: 3, host: false));
        await tap(t, 'Entrar com 200');
        expect(find.text(text), findsOneWidget);
        expect(
          find.text('Entrar com 200'),
          open_ ? findsOneWidget : findsNothing,
        );
      });
    }

    const account =
        'Para jogar com fichas entre amigos, salve sua conta no Google Play '
        'Games. Você pode esperar na sala enquanto isso.';
    const debt =
        'Sua conta tem uma dívida de fichas. Por enquanto, ela não entra em '
        'partidas com amigos.';
    // 1.000.000 ms é 00:16:40 UTC: o horário esperado sai do mesmo fuso do app.
    final retry = DateTime.fromMillisecondsSinceEpoch(1000000 + 3600000);
    final shownAt = retry.add(const Duration(seconds: 20)); // minuto seguinte
    final now = DateTime.fromMillisecondsSinceEpoch(1000000);
    String two(int n) => '$n'.padLeft(2, '0');
    final limitText =
        'Esta entrada passaria do limite de 1.200 fichas perdidas em 24 horas '
        'na sala de amigos. Você pode entrar de novo a partir de '
        '${shownAt.day == now.day ? 'hoje' : 'amanhã'}, '
        '${two(shownAt.hour)}:${two(shownAt.minute)}.';
    final limitData = {'limit': 1200, 'retryAt': retry.millisecondsSinceEpoch};

    for (final (size, scale) in const [
      (Size(320, 568), 1.3),
      (Size(360, 800), 1.0),
      (Size(768, 1024), 1.0),
    ]) {
      final suffix = '${size.width.toInt()}_${scale.toStringAsFixed(1)}';
      for (final (name, code, text, actions) in [
        ('conta', 'STORE_ACCOUNT_REQUIRED', account, ['Salvar a conta']),
        ('limite', 'PRIVATE_LOSS_LIMIT', limitText, ['Entendi']),
        ('divida', 'CHIP_DEBT', debt, <String>[]),
      ]) {
        testWidgets('aviso de $name desde a chegada $suffix', (t) async {
          final entry = {
            'code': code,
            if (code == 'PRIVATE_LOSS_LIMIT') ...limitData,
          };
          current(phase('waiting', host: false, yourEntry: entry));
          await open(t, size: size, scale: scale);
          expect(find.text(text), findsOneWidget);
          for (final label in ['Salvar a conta', 'Entendi']) {
            expect(
              find.text(label),
              actions.contains(label) ? findsOneWidget : findsNothing,
            );
          }
          expect(find.textContaining('Loja'), findsNothing);
          expect(find.text('Sair da sala'), findsOneWidget); // segue na espera
          await shot(t, '7-aviso-${name}_$suffix');

          // A rodada abre: a pessoa vê a janela e só é barrada ao confirmar.
          current(
            phase(
              'confirming',
              version: 3,
              host: false,
              start: round(),
              yourEntry: entry,
            ),
          );
          await poll(t);
          rest.on(
            confirm,
            RestResponse(code == 'STORE_ACCOUNT_REQUIRED' ? 403 : 409, {
              'error': {'code': code},
              if (code == 'PRIVATE_LOSS_LIMIT') ...limitData,
            }),
          );
          await tap(t, 'Entrar com 200');
          expect(find.text(text), findsOneWidget);
          expect(find.text('Entrar com 200'), findsOneWidget);
          await shot(t, '8-recusa-${name}_$suffix');
          expect(rest.to(cancel), isEmpty);
        });
      }
    }

    testWidgets('limite dispensado não volta na leitura, só se tentar entrar', (
      t,
    ) async {
      current(
        phase(
          'waiting',
          canStart: true,
          yourEntry: {'code': 'PRIVATE_LOSS_LIMIT', ...limitData},
        ),
      );
      await open(t);
      await tap(t, 'Entendi');
      await poll(t);
      expect(find.text(limitText), findsNothing);
      await tap(t, 'Começar');
      expect(find.text(limitText), findsOneWidget);
      expect(find.text('Entrar com 200'), findsNothing);
      await tap(t, 'Entendi');
      expect(find.text(limitText), findsNothing);
      // Outro aviso não herda o botão.
      current(phase('waiting', version: 3, notice: ('START_EXPIRED', 3, null)));
      await poll(t);
      expect(find.textContaining('confirmaram a tempo'), findsOneWidget);
      expect(find.text('Entendi'), findsNothing);
    });

    testWidgets('anfitrião convidado: barrado em Começar; conta salva libera', (
      t,
    ) async {
      provider = StoreProvider.apple;
      current(
        phase(
          'waiting',
          canStart: true,
          yourEntry: {'code': 'STORE_ACCOUNT_REQUIRED'},
        ),
      );
      await open(t);
      expect(find.textContaining('no Game Center.'), findsOneWidget);
      await tap(t, 'Começar');
      expect(find.text('Entrar com 200'), findsNothing);
      expect(rest.to(start), isEmpty);
      await tap(t, 'Salvar a conta');
      expect(saves, 1);
      // Mesma versão da sala: o aviso some assim mesmo.
      current(phase('waiting', canStart: true));
      await tap(t, 'Atualizar');
      expect(find.text('Salvar a conta'), findsNothing);
      await tap(t, 'Começar');
      expect(find.text('Entrar com 200'), findsOneWidget);
    });

    for (final (code, text) in [
      ('YOUR_ACCOUNT', account),
      ('YOUR_DEBT', debt),
      ('YOUR_LIMIT', limitText),
    ]) {
      testWidgets('aviso $code depois da rodada', (t) async {
        final json = phase('waiting', host: false, notice: (code, 2, null));
        if (code == 'YOUR_LIMIT') {
          json['notice'] = {
            ...json['notice']! as Map<String, Object?>,
            ...limitData,
          };
        }
        current(json);
        await open(t);
        expect(find.text(text), findsOneWidget);
      });
    }

    testWidgets('cobrança abrindo segura a entrada', (t) async {
      blocker = 'Espere a compra.';
      current(ready());
      await open(t);
      await tap(t, 'Começar');
      await tap(t, 'Entrar com 200');
      expect(find.text('Espere a compra.'), findsOneWidget);
      expect(rest.to(start), isEmpty);
    });

    testWidgets('minimizar na rodada: volta relendo, sem confirmar sozinho', (
      t,
    ) async {
      current(phase('confirming', host: false, start: round()));
      await open(t);
      t.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
      final reads = rest.to('GET $room/current').length;
      await t.pump(const Duration(seconds: 50));
      expect(rest.to('GET $room/current'), hasLength(reads));
      current(
        phase(
          'waiting',
          version: 3,
          host: false,
          notice: ('START_EXPIRED', 3, null),
        ),
      );
      t.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
      await t.pumpAndSettle();
      expect(find.textContaining('confirmaram a tempo'), findsOneWidget);
      expect(rest.to(confirm), isEmpty);
    });

    testWidgets('LEFT_FOR_TABLE explica por que a sala sumiu', (t) async {
      rest.defaults['GET $room/current'] = const RestResponse(404, {
        'error': {'code': 'NOT_FOUND', 'reason': 'LEFT_FOR_TABLE'},
      });
      await open(t);
      expect(
        find.text('Você saiu da sala ao sentar em outra mesa.'),
        findsOneWidget,
      );
    });

    testWidgets('servidor sem os campos novos fica como hoje', (t) async {
      rest.defaults['GET $room/current'] = snapshot({
        'canStart': true,
        'startBlockedReason': null,
      });
      await open(t);
      await tap(t, 'Começar');
      expect(find.text('O jogo ainda não está disponível.'), findsOneWidget);
      expect(find.text('Entrar com 200'), findsNothing);
      expect(rest.requests.where((r) => r.path.contains('start')), isEmpty);
    });

    testWidgets(
      'APP-T7-02: troca de conta fecha draft aberto e limpa estado local',
      (t) async {
        current(ready());
        await open(t);
        await tap(t, 'Começar');
        expect(find.text('Entrar com 200'), findsOneWidget);
        await t.runAsync(rig.switchAccount);
        await t.pumpAndSettle();
        expect(find.text('Entrar com 200'), findsNothing);
      },
    );

    for (final (status, code, reread) in [
      (409, 'START_FAILED', false),
      (503, 'NOT_AVAILABLE', true),
      (409, 'NOT_HOST', true),
      (403, 'SOCIAL_SUSPENDED', false),
    ]) {
      testWidgets('APP-T7-04: POST /start com $code fecha Confirmar entrada', (
        t,
      ) async {
        current(ready());
        await open(t);
        await tap(t, 'Começar');
        expect(find.text('Entrar com 200'), findsOneWidget);
        rest.on(start, refusal(status, code));
        if (code == 'NOT_AVAILABLE') {
          current(phase('waiting', version: 1, canStart: false, blocked: 'NOT_AVAILABLE'));
        }
        final readsBefore = rest.to('GET $room/current').length;
        await tap(t, 'Entrar com 200');
        expect(find.text('Entrar com 200'), findsNothing);
        if (reread) {
          expect(rest.to('GET $room/current').length, greaterThan(readsBefore));
        }
      });
    }

    testWidgets(
      'APP-T7-04: canStart virando false na mesma versão fecha draft',
      (t) async {
        current(ready(version: 1));
        await open(t);
        await tap(t, 'Começar');
        expect(find.text('Entrar com 200'), findsOneWidget);
        current(
          phase('waiting', version: 1, canStart: false, blocked: 'NOT_AVAILABLE'),
        );
        await poll(t);
        expect(find.text('Entrar com 200'), findsNothing);
      },
    );

    testWidgets(
      'APP-T7-05: fim do backoff de 429 em segundo plano não chama GET /current',
      (t) async {
        current(ready());
        await open(t);
        rest.on('GET $room/current', refusal(429, 'RATE_LIMITED'));
        await poll(t);
        final container = ProviderScope.containerOf(
          t.element(find.byType(PrivateRoomScreen)),
        );
        container.read(roomStoreProvider.notifier).forgetRoom();
        await t.pump();
        t.binding.handleAppLifecycleStateChanged(AppLifecycleState.inactive);
        final reads = rest.to('GET $room/current').length;
        await t.pump(const Duration(seconds: 61));
        expect(rest.to('GET $room/current'), hasLength(reads));
      },
    );

    testWidgets(
      'APP-T7-06: aviso de limite usa DigitText para algarismos e horário',
      (t) async {
        current(
          phase(
            'waiting',
            host: false,
            yourEntry: {'code': 'PRIVATE_LOSS_LIMIT', ...limitData},
          ),
        );
        await open(t);
        final digits = find.byWidgetPredicate(
          (w) => w is DigitText && w.text == limitText,
        );
        expect(digits, findsOneWidget);
      },
    );

    testWidgets(
      'APP-T7-07: POST /leave com 409 SEATED mostra texto da spec e relê sala',
      (t) async {
        current(ready());
        await open(t);
        rest.on('POST $room/leave', refusal(409, 'SEATED'));
        final readsBefore = rest.to('GET $room/current').length;
        await tap(t, 'Sair da sala');
        expect(
          find.text('Você já está em outra mesa ou na fila.'),
          findsOneWidget,
        );
        expect(
          find.text('Saia da mesa para entrar na sala.'),
          findsNothing,
        );
        expect(rest.to('GET $room/current').length, greaterThan(readsBefore));
      },
    );

    testWidgets(
      'APP-T7-10/12: prazo e retryAt usam ServerClock com offset != 0 (ignoram relógio do aparelho)',
      (t) async {
        // Relógio local 12h atrasado em relação ao servidor (offset = +12h), em dias diferentes:
        // servidor = 16/06 00:30, aparelho = 15/06 12:30, retryAt = 16/06 01:30 ("hoje" no
        // servidor, mas "amanhã" pelo relógio local).
        final serverMs = DateTime(2026, 6, 16, 0, 30).millisecondsSinceEpoch;
        final localMs = serverMs - const Duration(hours: 12).inMilliseconds;
        customClock = ServerClock(localNow: () => localMs)
          ..addServerTime(serverMs);
        final retryMs = serverMs + const Duration(hours: 1).inMilliseconds;
        final expectedAt = DateTime.fromMillisecondsSinceEpoch(retryMs);
        final hh = '${expectedAt.hour}'.padLeft(2, '0');
        final mm = '${expectedAt.minute}'.padLeft(2, '0');
        current(
          phase(
            'confirming',
            host: false,
            start: {
              'startId': 's1',
              'deadline': serverMs + 25000,
              'youConfirmed': false,
              'confirmed': const <String>[],
            },
            yourEntry: {
              'code': 'PRIVATE_LOSS_LIMIT',
              'limit': 1200,
              'retryAt': retryMs,
            },
          ),
        );
        await open(t);
        expect(find.text('Faltam 25 segundos.'), findsOneWidget);
        expect(
          find.textContaining('a partir de hoje, $hh:$mm.'),
          findsOneWidget,
        );
      },
    );
  });
}
