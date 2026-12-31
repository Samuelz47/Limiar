import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/rendering.dart';
import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/share/share_sheet.dart';
import 'package:limiar/core/social/social_api.dart';
import 'package:limiar/core/social/social_store.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/friends/friends_parts.dart';
import 'package:limiar/features/friends/friends_screen.dart';
import 'package:limiar/features/friends/friends_texts.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:qr/qr.dart';

import '../../support/hub_fakes.dart';
import '../../support/shop_fakes.dart';
import '../../support/social_fakes.dart';
import '../../support/table_harness.dart'
    show loadAppFonts, settleImages, useScreen;
import '../lobby/back_button.dart';

/// Pasta para gravar as telas em PNG (avaliação do PO); vazia, nada é gravado.
const String _shots = String.fromEnvironment('FRIENDS_SHOTS');

/// S1-T8: tela Amigos e rodapé do lobby (`docs/05` §4.12).
void main() {
  setUpAll(loadAppFonts);

  late HubClient hub;
  late FakeSocialServer server;
  late SocialServices? social;
  String? clipboard;
  final shared = <String>[];
  bool shareOpens = true;

  setUp(() async {
    hub = HubClient(
      transport: FakeTransport(),
      clock: ServerClock(),
      clockSamplesOnConnect: 0,
    );
    await hub.start();
    server = FakeSocialServer();
    social = await readySocial(server);
    clipboard = null;
    shared.clear();
    shareOpens = true;
    final messenger =
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    messenger.setMockMethodCallHandler(SystemChannels.platform, (call) async {
      if (call.method == 'Clipboard.setData') {
        clipboard = (call.arguments as Map)['text'] as String;
      }
      if (call.method == 'Clipboard.getData') {
        return <String, dynamic>{'text': clipboard};
      }
      return null;
    });
    messenger.setMockMethodCallHandler(kShareChannel, (call) async {
      shared.add(call.arguments as String);
      return shareOpens;
    });
  });

  tearDown(() {
    social?.session.dispose();
    social?.age.dispose();
    return hub.dispose();
  });

  Future<void> settle(WidgetTester tester) async {
    for (var i = 0; i < 3; i++) {
      await tester.runAsync(() => Future<void>.delayed(Duration.zero));
      await tester.pump(const Duration(milliseconds: 300));
    }
  }

  Future<void> openLobby(
    WidgetTester tester, {
    Size size = const Size(390, 844),
    double textScale = 1,
  }) async {
    useScreen(tester, logical: size, dpr: 2, textScale: textScale);
    tester.platformDispatcher.accessibilityFeaturesTestValue =
        const FakeAccessibilityFeatures(disableAnimations: true);
    addTearDown(tester.platformDispatcher.clearAccessibilityFeaturesTestValue);
    await tester.pumpWidget(
      RepaintBoundary(
        key: const Key('shot'),
        child: WidgetsApp(
          color: const Color(0xFF000000),
          debugShowCheckedModeBanner: false,
          pageRouteBuilder: <T>(settings, builder) => PageRouteBuilder<T>(
            settings: settings,
            pageBuilder: (context, a, b) => builder(context),
          ),
          home: LobbyFlow(hub: hub, rest: authedFor(server), social: social),
        ),
      ),
    );
    await settle(tester);
  }

  Future<void> tapOn(WidgetTester tester, Finder target) async {
    await tester.ensureVisible(target);
    await tester.pump();
    await tester.tap(target);
    await settle(tester);
  }

  Future<void> tapText(WidgetTester tester, String text) =>
      tapOn(tester, find.text(text));

  Future<void> openFriends(
    WidgetTester tester, {
    Size size = const Size(390, 844),
    double textScale = 1,
  }) async {
    await openLobby(tester, size: size, textScale: textScale);
    await tapText(tester, 'Amigos');
    expect(find.byType(FriendsScreen), findsOneWidget);
  }

  Finder options(String name) => find.bySemanticsLabel('Opções de $name');

  String notice(WidgetTester tester) =>
      tester.widget<Text>(find.byKey(const Key('friends-notice'))).data!;

  /// O container do fluxo fica abaixo do LobbyFlow: procura por um descendente.
  SocialStore flowStore(WidgetTester tester) => ProviderScope.containerOf(
    tester.element(find.text('JOGAR')),
    listen: false,
  ).read(socialStoreProvider.notifier);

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

  group('rodapé do lobby', () {
    testWidgets('ligado: Loja, Recompensas ao centro e Amigos, sem Perfil', (
      tester,
    ) async {
      await openLobby(tester);
      final x = <double>[
        for (final t in <String>['Loja', 'Recompensas', 'Amigos'])
          tester.getCenter(find.text(t)).dx,
      ];
      expect(x[0], lessThan(x[1]));
      expect(x[1], closeTo(195, 1));
      expect(x[1], lessThan(x[2]));
      expect(find.text('Perfil'), findsNothing);
      expect(server.socialCalls, isEmpty, reason: 'nada a mais no lobby');
      await shot(tester, 'lobby');

      await tapOn(tester, find.byKey(const Key('lobby-profile')));
      expect(find.byKey(const Key('profile-name')), findsOneWidget);
      expect(find.text('Corvo'), findsOneWidget);
      await tapOn(tester, backButton());
      expect(find.text('JOGAR'), findsOneWidget);
    });

    testWidgets('sem serviço ou desligado no servidor: o de antes', (
      tester,
    ) async {
      Future<void> check() async {
        expect(find.text('Amigos'), findsNothing);
        expect(find.text('Loja'), findsOneWidget);
        expect(find.text('Recompensas'), findsOneWidget);
        expect(find.text('Jogador_482'), findsOneWidget);
        expect(server.socialCalls, isEmpty);
        await tester.pumpWidget(const SizedBox());
      }

      server.enabled = false;
      await openLobby(tester);
      await check();
      social!.session.dispose();
      social!.age.dispose();
      social = null;
      await openLobby(tester);
      await check();
    });

    testWidgets('desligado com Amigos aberto: avisa e some do rodapé', (
      tester,
    ) async {
      await openLobby(tester);
      server.enabled = false;
      await tapText(tester, 'Amigos');
      expect(find.text(kFriendsUnavailable), findsOneWidget);
      await shot(tester, 'indisponivel');
      await tapOn(tester, backButton());
      expect(find.text('Amigos'), findsNothing);
      expect(find.text('Loja'), findsOneWidget);
    });
  });

  testWidgets('lista: nick, sem presença, saldo nem botão da mesa privada', (
    tester,
  ) async {
    await openFriends(tester);
    for (final t in <String>[
      'Corvo',
      'Luna',
      'Ravi',
      'Antes: Ravi_Antigo',
      kNoNickname,
      'Pedidos (2)',
      'Bloqueados (1)',
    ]) {
      expect(find.text(t), findsOneWidget, reason: t);
    }
    for (final t in <String>['nline', 'ffline', 'mesa', 'Jogar', '3150']) {
      expect(find.textContaining(t), findsNothing, reason: t);
    }
    expect(find.text('Jogador_482'), findsNothing, reason: 'nome gerado');
    await shot(tester, 'amigos_sem_presenca');
  });

  testWidgets('presença: online, offline e não informada, só na turma', (
    tester,
  ) async {
    server.friends[0]['online'] = true;
    server.friends[1]['online'] = false;
    await openFriends(tester);
    expect(find.text('Online'), findsOneWidget);
    expect(find.text('Offline'), findsOneWidget);
    expect(find.text('Antes: Ravi_Antigo'), findsOneWidget);
    // o terceiro não trouxe o campo: a linha de sempre
    expect(find.textContaining('Amigos desde'), findsOneWidget);
    expect(server.socialCalls, hasLength(1), reason: 'nenhuma consulta a mais');
    await shot(tester, 'amigos');
    await tapText(tester, 'Pedidos (2)');
    expect(find.textContaining('nline'), findsNothing);
    expect(find.textContaining('ffline'), findsNothing);
  });

  testWidgets('avatar e nome próprios abrem o mesmo Perfil e voltam a Amigos', (
    tester,
  ) async {
    await openFriends(tester);
    await tapOn(tester, find.byKey(const Key('friends-me')));
    expect(find.byKey(const Key('profile-name')), findsOneWidget);
    await tester.binding.handlePopRoute();
    await settle(tester);
    expect(find.byType(FriendsScreen), findsOneWidget);
    await tester.binding.handlePopRoute();
    await settle(tester);
    expect(find.text('JOGAR'), findsOneWidget);
  });

  testWidgets('vazio', (tester) async {
    server.empty();
    await openFriends(tester);
    expect(find.text(kFriendsEmpty), findsOneWidget);
    expect(find.text('Pedidos'), findsOneWidget);
    expect(find.textContaining('Bloqueados'), findsNothing);
    await shot(tester, 'vazio');
    await tapText(tester, 'Pedidos');
    expect(find.text(kNoIncoming), findsOneWidget);
    expect(find.text(kNoOutgoing), findsOneWidget);
  });

  testWidgets('carregando e erro na primeira leitura, com nova tentativa', (
    tester,
  ) async {
    server.failList = 1;
    await openLobby(tester);
    await tester.tap(find.text('Amigos'));
    await tester.pump();
    expect(find.text('Carregando...'), findsOneWidget);
    await settle(tester);
    expect(find.text(socialErrorText(SocialFailure.server)), findsOneWidget);
    await shot(tester, 'erro');
    await tapText(tester, 'Tentar de novo');
    expect(find.text('Luna'), findsOneWidget);
  });

  testWidgets('falha ao reler depois da ação: mantém a lista e avisa', (
    tester,
  ) async {
    await openFriends(tester);
    await tapOn(tester, options('Luna'));
    await tapText(tester, 'Remover amigo');
    server.failList = 1;
    await tapText(tester, 'Remover');
    expect(find.text(kStaleList), findsOneWidget);
    expect(find.text('Luna'), findsOneWidget);
    await tapText(tester, 'Atualizar');
    expect(find.text(kStaleList), findsNothing);
    expect(find.text('Luna'), findsNothing);
  });

  testWidgets('sem nick: explica e leva ao Perfil', (tester) async {
    server.nickname = null;
    await openFriends(tester);
    expect(find.text(kNicknameNeeded), findsOneWidget);
    await shot(tester, 'sem_nick');
    await tapText(tester, 'Ir para o Perfil');
    expect(find.byKey(const Key('profile-name')), findsOneWidget);
  });

  testWidgets('remover, bloquear e denunciar um amigo', (tester) async {
    await openFriends(tester);
    await tapOn(tester, options('Luna'));
    await shot(tester, 'opcoes');
    await tapText(tester, 'Denunciar');
    await tapText(tester, 'Assédio');
    expect(server.lastPost.path, '/api/friends/reports');
    expect(server.lastPost.body, {'friendId': 'f1', 'reason': 'harassment'});
    expect(notice(tester), 'Denúncia enviada.');

    await tapOn(tester, options('Luna'));
    await tapText(tester, 'Remover amigo');
    // fechar não remove
    final before = server.requests.length;
    await tester.binding.handlePopRoute();
    await settle(tester);
    expect(server.requests.length, before);
    await tapOn(tester, options('Luna'));
    await tapText(tester, 'Remover amigo');
    await tapText(tester, 'Remover');
    expect(server.lastPost.path, '/api/friends/remove');
    expect(find.text('Luna'), findsNothing);

    await tapOn(tester, options('Ravi'));
    await tapText(tester, 'Bloquear');
    await tapText(tester, 'Bloquear e denunciar');
    await tapText(tester, 'Nick ofensivo');
    expect(server.lastPost.path, '/api/friends/blocks');
    expect(server.lastPost.body, {
      'friendId': 'f2',
      'report': 'offensive_name',
    });
    expect(find.text('Ravi'), findsNothing);
  });

  testWidgets('pedidos: aceitar, recusar, bloquear e cancelar', (tester) async {
    await openFriends(tester);
    await tapText(tester, 'Pedidos (2)');
    expect(find.text(kSimilarNickname), findsOneWidget);
    await shot(tester, 'pedidos');
    await tapOn(tester, find.text('Aceitar').first);
    expect(server.lastPost.body, {'requestId': 'r1'});
    expect(notice(tester), kNowFriends);
    await tapOn(tester, options('Lvna'));
    await tapText(tester, 'Bloquear');
    await tapText(tester, 'Bloquear');
    expect(server.lastPost.body, {'requestId': 'r2'});
    expect(find.text(kNoIncoming), findsOneWidget);
    await tapText(tester, 'Cancelar');
    expect(server.lastPost.path, '/api/friends/requests/cancel');
    expect(find.text(kNoOutgoing), findsOneWidget);
  });

  testWidgets('aceitar um pedido que sumiu: avisa e relê a lista', (
    tester,
  ) async {
    await openFriends(tester);
    await tapText(tester, 'Pedidos (2)');
    server
      ..refuse = (404, 'NOT_FOUND')
      ..incoming = [];
    await tapOn(tester, find.text('Aceitar').first);
    expect(notice(tester), socialErrorText(SocialFailure.notFound));
    expect(find.text(kNoIncoming), findsOneWidget);
  });

  testWidgets('desbloquear', (tester) async {
    await openFriends(tester);
    await tapText(tester, 'Bloqueados (1)');
    await tapOn(tester, options('Tigre_9'));
    await tapText(tester, 'Desbloquear');
    expect(server.lastPost.path, '/api/friends/blocks/remove');
    expect(server.lastPost.body, {'blockId': 'b1'});
    expect(find.text(kNoBlocked), findsOneWidget);
  });

  testWidgets('meu código: QR do link, copiar e compartilhar', (tester) async {
    await openFriends(tester);
    await tapText(tester, 'Adicionar');
    const link = 'https://limiar.mastsoft.tech/amigo#$kMyCode';
    expect(tester.widget<FriendQr>(find.byType(FriendQr)).data, link);
    expect(find.text('K7Q2M-9XR4T'), findsOneWidget);
    await shot(tester, 'adicionar');
    await tapText(tester, 'Copiar código');
    expect(clipboard, 'K7Q2M-9XR4T');
    await tapText(tester, 'Copiar link');
    expect(clipboard, link);
    await tapText(tester, 'COMPARTILHAR');
    expect(shared.single, contains(link));
    // a folha não abriu: o link vai para a área de transferência
    clipboard = null;
    shareOpens = false;
    await tapText(tester, 'COMPARTILHAR');
    expect(clipboard, link);
    expect(notice(tester), kShareFailed);
  });

  testWidgets('pedir por código: digitado, e cada recusa com o seu texto', (
    tester,
  ) async {
    await openFriends(tester);
    await tapText(tester, 'Adicionar');
    final field = find.byKey(const Key('friends-code-input'));
    await tester.enterText(field, 'curto');
    await tapText(tester, 'Enviar pedido');
    expect(notice(tester), socialErrorText(SocialFailure.friendCodeInvalid));

    await tester.enterText(field, 'a7q2m-9xr4t');
    for (final (status, code, failure) in <(int, String, SocialFailure)>[
      (404, 'FRIEND_CODE_INVALID', SocialFailure.friendCodeInvalid),
      (409, 'SELF', SocialFailure.self),
      (409, 'ALREADY_FRIENDS', SocialFailure.alreadyFriends),
      (409, 'BLOCKED_BY_YOU', SocialFailure.blockedByYou),
      (409, 'FRIENDS_FULL', SocialFailure.friendsFull),
      (409, 'NICKNAME_REQUIRED', SocialFailure.nicknameRequired),
      (429, 'RATE_LIMITED', SocialFailure.rateLimited),
    ]) {
      server.refuse = (status, code);
      await tapText(tester, 'Enviar pedido');
      expect(notice(tester), socialErrorText(failure), reason: code);
    }
    await tapText(tester, 'Enviar pedido');
    expect(server.lastPost.body, {'code': kOtherCode});
    expect(notice(tester), kRequestSent);
    expect(tester.widget<EditableText>(field).controller.text, isEmpty);
  });

  testWidgets('link colado pede confirmação antes de qualquer pedido', (
    tester,
  ) async {
    await openFriends(tester);
    await tapText(tester, 'Adicionar');
    clipboard = kInviteLink;
    await tapText(tester, 'Colar');
    await tapText(tester, 'Enviar pedido');
    expect(find.text('Pedir amizade?'), findsOneWidget);
    expect(server.requests.where((r) => r.method == 'POST'), isEmpty);
    await tapText(tester, 'Agora não');
    expect(find.text('Pedir amizade?'), findsNothing);
    expect(server.requests.where((r) => r.method == 'POST'), isEmpty);
  });

  testWidgets('link aberto no lobby leva à confirmação; recusa fica nela', (
    tester,
  ) async {
    await openLobby(tester);
    expect(flowStore(tester).receiveLink(kInviteLink), isTrue);
    await settle(tester);
    expect(find.text('Pedir amizade?'), findsOneWidget);
    expect(find.textContaining('A7Q2M-9XR4T'), findsOneWidget);
    expect(server.requests.where((r) => r.method == 'POST'), isEmpty);
    await shot(tester, 'confirmar_link');
    server.refuse = (409, 'ALREADY_FRIENDS');
    final send = find.text('Enviar pedido');
    await tapOn(tester, send);
    expect(notice(tester), socialErrorText(SocialFailure.alreadyFriends));
    await tapOn(tester, send);
    expect(server.lastPost.body, {'code': kOtherCode});
    expect(find.text('Pedir amizade?'), findsNothing);
    expect(notice(tester), kRequestSent);
  });

  for (final size in <Size>[const Size(320, 568), const Size(360, 640)]) {
    testWidgets('texto 1,3 em ${size.width.toInt()} dp: nada estoura', (
      tester,
    ) async {
      server.nickname = 'WWWWWWWWWWWWWWWW';
      server.friends.first['nickname'] = 'MMMMMMMMMMMMMMMM';
      server.friends[0]['online'] = true;
      server.friends[1]['online'] = false;
      await openLobby(tester, size: size, textScale: 1.3);
      final w = size.width.toInt();
      await shot(tester, 'lobby_${w}_1_3');
      await tapText(tester, 'Amigos');
      await shot(tester, 'amigos_${w}_1_3');
      await tapOn(tester, options('MMMMMMMMMMMMMMMM'));
      await tapText(tester, 'Bloquear');
      await shot(tester, 'bloquear_${w}_1_3');
      await tapOn(tester, find.byKey(const Key('friends-popup-close')));
      await tapText(tester, 'Adicionar');
      await shot(tester, 'adicionar_${w}_1_3');
      await tapOn(tester, backButton());
      await tapText(tester, 'Pedidos (2)');
      await shot(tester, 'pedidos_${w}_1_3');
    });
  }

  testWidgets('teclado aberto: o campo do código continua visível', (
    tester,
  ) async {
    await openFriends(tester, size: const Size(360, 640));
    await tapText(tester, 'Adicionar');
    final field = find.byKey(const Key('friends-code-input'));
    await tester.ensureVisible(field);
    await tester.showKeyboard(field);
    tester.view.viewInsets = const FakeViewPadding(bottom: 600);
    addTearDown(tester.view.resetViewInsets);
    await settle(tester);
    expect(tester.takeException(), isNull);
    expect(tester.getRect(field).bottom, lessThanOrEqualTo(340));
  });

  test('todo erro tem texto próprio', () {
    final texts = SocialFailure.values.map(socialErrorText).toSet();
    expect(texts, hasLength(SocialFailure.values.length));
    expect(texts, isNot(contains(kActionFailed)));
  });

  test('o link cabe num QR pequeno', () {
    final code = QrCode(payload: QrPayload.fromString(kInviteLink));
    expect(code.typeNumber, lessThanOrEqualTo(4));
  });
}
