import 'dart:async';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/rendering.dart';
import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/push/push_store.dart';
import 'package:limiar/core/social/account_scope.dart';
import 'package:limiar/core/social/room_links.dart';
import 'package:limiar/core/social/room_store.dart';
import 'package:limiar/core/social/social_store.dart';
import 'package:limiar/features/friends/friends_screen.dart';
import 'package:limiar/features/friends/friends_parts.dart';
import 'package:limiar/features/lobby/lobby_screen.dart';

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
  setUp(() async {
    rig = AccountRig();
    await rig.enter();
    social = await readySocial(FakeSocialServer()..friends.removeLast());
    platform = FakePushPlatform();
    rest = rig.rest;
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
}
