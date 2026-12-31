import 'dart:async';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/rendering.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/share/share_sheet.dart';
import 'package:limiar/core/social/social_api.dart';
import 'package:limiar/core/social/social_store.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/friends/friends_parts.dart';
import 'package:limiar/features/friends/friends_screen.dart';
import 'package:limiar/features/friends/friends_texts.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/profile/nickname_screen.dart';
import 'package:limiar/features/profile/nickname_texts.dart';

import '../../support/hub_fakes.dart';
import '../../support/shop_fakes.dart';
import '../../support/social_fakes.dart';
import '../../support/table_harness.dart'
    show loadAppFonts, settleImages, useScreen;
import '../lobby/back_button.dart';

/// Pasta para gravar as telas em PNG; vazia, nada é gravado.
const String _shots = String.fromEnvironment('NICKNAME_SHOTS');
const String _generated = 'Jogador_482';
const Key _input = Key('nickname-input');
const Key _errorKey = Key('nickname-error');
const Key _wait = Key('nickname-wait');
const Key _rules = Key('nickname-rules');
const int _hour = 3600000;

/// S1-T15: nick no Perfil e "Trocar código" (`docs/05` §4.2 e §4.12, `03` §3.10.2).
void main() {
  setUpAll(loadAppFonts);

  late HubClient hub;
  late _ProfileServer server;
  late SocialServices? social;
  late int local;

  setUp(() async {
    // o relógio do aparelho está 3 h atrasado: só o do servidor pode decidir a espera
    local = kNickServerNow - 3 * _hour;
    hub = HubClient(
      transport: FakeTransport(),
      clock: ServerClock(localNow: () => local, wallNow: () => local)
        ..addServerTime(kNickServerNow),
      clockSamplesOnConnect: 0,
    );
    await hub.start();
    server = _ProfileServer();
    social = await readySocial(server);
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

  Future<void> tapOn(WidgetTester tester, Finder target) async {
    await tester.ensureVisible(target);
    await tester.pump();
    await tester.tap(target);
    await settle(tester);
  }

  Future<void> tapText(WidgetTester tester, String text) =>
      tapOn(tester, find.text(text));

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

  Future<void> openEditor(
    WidgetTester tester, {
    Size size = const Size(390, 844),
    double textScale = 1,
  }) async {
    await openLobby(tester, size: size, textScale: textScale);
    await tapOn(tester, find.byKey(const Key('lobby-profile')));
    await tapText(tester, 'Editar nick');
    expect(find.byType(NicknameScreen), findsOneWidget);
  }

  Future<void> type(WidgetTester tester, String text) async {
    await tester.enterText(find.byKey(_input), text);
    await tester.pump();
  }

  String typed(WidgetTester tester) =>
      tester.widget<EditableText>(find.byKey(_input)).controller.text;

  String? error(WidgetTester tester) => find.byKey(_errorKey).evaluate().isEmpty
      ? null
      : tester.widget<Text>(find.byKey(_errorKey)).data;

  String profileName(WidgetTester tester) =>
      tester.widget<Text>(find.byKey(const Key('profile-name'))).data!;

  Iterable<Object?> sent() => server.requests
      .where((r) => r.path == '/api/me/nickname')
      .map((r) => r.body);

  bool saveEnabled(WidgetTester tester) => tester
      .getSemantics(find.bySemanticsLabel('Salvar nick'))
      .flagsCollection
      .isEnabled
      .toBoolOrNull()!;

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

  testWidgets('social desligado: Perfil sem "Editar nick" e com o gerado', (
    tester,
  ) async {
    server.enabled = false;
    await openLobby(tester);
    await tapOn(tester, find.byKey(const Key('lobby-profile')));
    expect(profileName(tester), _generated);
    expect(find.text('Editar nick'), findsNothing);
    expect(find.text('Compartilhar perfil'), findsNothing);
    expect(server.socialCalls, isEmpty);
  });

  testWidgets('Perfil: QR sob demanda, sem rede, erro e nova tentativa', (
    tester,
  ) async {
    final pending = Completer<RestResponse>();
    server.pending = pending;
    await openLobby(tester, size: const Size(320, 568), textScale: 1.3);
    await tapOn(tester, find.byKey(const Key('lobby-profile')));
    expect(server.socialCalls, isEmpty);
    await tapText(tester, 'Compartilhar perfil');
    expect(find.text('Carregando…'), findsOneWidget);
    server.pending = null;
    pending.completeError(const RestNetworkException('sem rede'));
    await settle(tester);
    expect(find.text(socialErrorText(SocialFailure.network)), findsOneWidget);
    server.failList = 1;
    await tapText(tester, 'Tentar de novo');
    expect(find.text(socialErrorText(SocialFailure.server)), findsOneWidget);
    await tapText(tester, 'Tentar de novo');
    expect(
      tester.widget<FriendQr>(find.byType(FriendQr)).data,
      'https://limiar.mastsoft.tech/amigo#$kMyCode',
    );
    expect(find.text('K7Q2M-9XR4T'), findsOneWidget);
    await tapText(tester, 'Fechar QR');
    expect(find.byType(FriendQr), findsNothing);
  });

  testWidgets(
    'Compartilhar envia só código e link de amizade, mesmo sem nick',
    (tester) async {
      server.nickname = null;
      final messenger =
          TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
      final sent = <String>[];
      messenger.setMockMethodCallHandler(kShareChannel, (call) async {
        sent.add(call.arguments as String);
        return true;
      });
      addTearDown(
        () => messenger.setMockMethodCallHandler(kShareChannel, null),
      );
      await openLobby(tester);
      await tapOn(tester, find.byKey(const Key('lobby-profile')));
      await tapText(tester, 'Compartilhar perfil');
      await tapText(tester, 'Compartilhar');
      expect(sent, [
        inviteMessage(
          'K7Q2M-9XR4T',
          Uri.parse('https://limiar.mastsoft.tech/amigo#$kMyCode'),
        ),
      ]);
      expect(sent.single, isNot(contains(_generated)));
    },
  );

  testWidgets('trocar: explica onde aparece, salva e atualiza tudo', (
    tester,
  ) async {
    server.rulesAccepted = true;
    await openLobby(tester);
    await tapOn(tester, find.byKey(const Key('lobby-profile')));
    expect(profileName(tester), 'Corvo');
    await shot(tester, 'perfil');
    await tapText(tester, 'Editar nick');
    expect(typed(tester), 'Corvo');
    expect(find.byKey(_wait), findsNothing);
    expect(find.byKey(_rules), findsNothing, reason: 'já tem nick');
    expect(
      find.textContaining('nome gerado: $_generated.', findRichText: true),
      findsOneWidget,
    );
    await shot(tester, 'editar');

    await type(tester, ' Corvo_Azul ');
    await tapText(tester, 'Salvar nick');
    expect(sent(), <Object>[
      <String, dynamic>{'nickname': 'Corvo_Azul'},
    ]);
    expect(find.byType(NicknameScreen), findsNothing);
    expect(profileName(tester), 'Corvo_Azul');
    await tapOn(tester, backButton());
    expect(find.text('Corvo_Azul'), findsOneWidget, reason: 'lobby');
    await tapText(tester, 'Amigos');
    expect(find.text('Corvo_Azul'), findsOneWidget, reason: 'Amigos');
  });

  testWidgets('cancelar e voltar do sistema não mandam nada', (tester) async {
    await openEditor(tester);
    await type(tester, 'Outro');
    await tapText(tester, 'Cancelar');
    expect(profileName(tester), 'Corvo');
    await tapText(tester, 'Editar nick');
    expect(typed(tester), 'Corvo');
    await tapText(tester, kUseGenerated);
    await tester.binding.handlePopRoute(); // fecha só a janela
    await settle(tester);
    expect(find.text('Usar nome gerado'), findsNothing);
    expect(find.byType(NicknameScreen), findsOneWidget);
    await tester.binding.handlePopRoute();
    await settle(tester);
    expect(profileName(tester), 'Corvo');
    expect(sent(), isEmpty);
  });

  testWidgets('formato: recusa local, sem chamada, e no máximo 16', (
    tester,
  ) async {
    await openEditor(tester);
    for (final bad in <String>[
      '',
      'ab',
      '1abc',
      'a__b',
      'abc_',
      'João',
      'a b c',
    ]) {
      await type(tester, bad);
      await tapText(tester, 'Salvar nick');
      expect(error(tester), socialErrorText(SocialFailure.nicknameInvalid));
      expect(typed(tester), bad);
    }
    expect(sent(), isEmpty);
    await type(tester, 'a' * 30);
    expect(typed(tester), 'a' * 16);
  });

  testWidgets('primeiro nick: regras numa caixa desmarcada', (tester) async {
    server.nickname = null;
    await openEditor(tester);
    expect(find.text(kUseGenerated), findsNothing);
    for (final rule in kRulesSummary) {
      expect(find.text(rule), findsOneWidget);
    }
    final box = find.bySemanticsLabel(kRulesAccept);
    expect(tester.getSemantics(box), isSemantics(isChecked: false));
    await shot(tester, 'primeiro-nick');
    await type(tester, 'Corvo_Azul');
    await tapText(tester, 'Salvar nick');
    expect(error(tester), socialErrorText(SocialFailure.rulesRequired));
    expect(sent(), isEmpty);

    await tapOn(tester, find.byKey(_rules));
    expect(tester.getSemantics(box), isSemantics(isChecked: true));
    expect(error(tester), isNull);
    await shot(tester, 'primeiro-nick-aceito');
    await tapText(tester, 'Salvar nick');
    expect(sent(), <Object>[
      <String, dynamic>{'nickname': 'Corvo_Azul', 'rulesAccepted': true},
    ]);
    expect(profileName(tester), 'Corvo_Azul');
  });

  testWidgets('RULES_REQUIRED do servidor mostra a caixa e guarda o texto', (
    tester,
  ) async {
    await openEditor(tester);
    await type(tester, 'Novo_Nick');
    await tapText(tester, 'Salvar nick');
    expect(error(tester), socialErrorText(SocialFailure.rulesRequired));
    expect(typed(tester), 'Novo_Nick');
    await tapOn(tester, find.byKey(_rules));
    await tapText(tester, 'Salvar nick');
    expect(profileName(tester), 'Novo_Nick');
  });

  testWidgets('espera: hora do servidor, botão preso e liberado no prazo', (
    tester,
  ) async {
    server
      ..rulesAccepted = true
      ..nicknameNextChangeAt = kNickServerNow + 23 * _hour + 10 * 60000;
    await openEditor(tester);
    expect(
      find.textContaining(
        'em 01/01 às 11:10. Faltam 23 h 10 min.',
        findRichText: true,
      ),
      findsOneWidget,
    );
    expect(saveEnabled(tester), isFalse);
    await shot(tester, 'espera');

    local += 23 * _hour + 10 * 60000;
    await tester.pump(const Duration(seconds: 15));
    expect(find.byKey(_wait), findsNothing);
    expect(saveEnabled(tester), isTrue);
  });

  testWidgets('na espera ainda dá para voltar ao nome gerado', (tester) async {
    server
      ..rulesAccepted = true
      ..nicknameNextChangeAt = kNickServerNow + _hour;
    await openEditor(tester);
    await tapText(tester, kUseGenerated);
    await shot(tester, 'nome-gerado');
    await tapText(tester, 'Usar nome gerado');
    expect(sent(), <Object>[
      <String, dynamic>{'nickname': null},
    ]);
    expect(profileName(tester), _generated);
    await tapText(tester, 'Editar nick');
    expect(find.byKey(_wait), findsOneWidget, reason: 'a espera não zera');
    expect(find.byKey(_rules), findsNothing, reason: 'já aceitou antes');
  });

  testWidgets('NICKNAME_COOLDOWN: usa o nextChangeAt da recusa', (
    tester,
  ) async {
    await openEditor(tester);
    server
      ..nicknameNextChangeAt = kNickServerNow + 2 * _hour
      ..refuse = (429, 'NICKNAME_COOLDOWN');
    await type(tester, 'Novo_Nick');
    await tapText(tester, 'Salvar nick');
    expect(error(tester), socialErrorText(SocialFailure.nicknameCooldown));
    expect(
      find.textContaining('às 14:00. Faltam 2 h.', findRichText: true),
      findsOneWidget,
    );
    expect(typed(tester), 'Novo_Nick');
  });

  testWidgets('cada recusa tem o seu texto e não apaga o campo', (
    tester,
  ) async {
    await openEditor(tester);
    final seen = <String>{};
    Future<void> check(SocialFailure failure) async {
      await type(tester, 'Novo_Nick');
      await tapText(tester, 'Salvar nick');
      expect(error(tester), socialErrorText(failure));
      expect(seen.add(error(tester)!), isTrue, reason: '$failure repetido');
      expect(typed(tester), 'Novo_Nick');
    }

    for (final (refuse, failure) in <((int, String), SocialFailure)>[
      ((400, 'NICKNAME_INVALID'), SocialFailure.nicknameInvalid),
      ((409, 'NICKNAME_NOT_ALLOWED'), SocialFailure.nicknameNotAllowed),
      ((429, 'RATE_LIMITED'), SocialFailure.rateLimited),
      ((500, 'INTERNAL'), SocialFailure.server),
    ]) {
      server.refuse = refuse;
      await check(failure);
      if (failure == SocialFailure.nicknameNotAllowed) {
        await shot(tester, 'erro');
      }
    }
    server.dropNickname = true;
    await check(SocialFailure.network);
    // a mesma tela tenta de novo e salva
    server.rulesAccepted = true;
    await tapText(tester, 'Salvar nick');
    expect(profileName(tester), 'Novo_Nick');
  });

  testWidgets('de Amigos sem nick: salvar volta para Amigos', (tester) async {
    server.nickname = null;
    await openLobby(tester);
    await tapText(tester, 'Amigos');
    expect(find.text(kNicknameNeeded), findsOneWidget);
    await tapText(tester, 'Ir para o Perfil');
    await tapText(tester, 'Editar nick');
    await type(tester, 'Corvo_Azul');
    await tapOn(tester, find.byKey(_rules));
    await tapText(tester, 'Salvar nick');
    expect(find.byType(FriendsScreen), findsOneWidget);
    expect(find.text('Corvo_Azul'), findsOneWidget);
    expect(find.text(kNicknameNeeded), findsNothing);
  });

  for (final width in <double>[320, 360]) {
    testWidgets(
      '${width.toInt()} dp, texto 1,3 e teclado: campo e botão livres',
      (tester) async {
        server.nickname = null;
        final size = Size(width, width == 320 ? 568 : 640);
        await openEditor(tester, size: size, textScale: 1.3);
        await shot(tester, '${width.toInt()}-primeiro-nick');
        const keyboard = 260.0;
        tester.view.viewInsets = const FakeViewPadding(bottom: keyboard * 2);
        addTearDown(tester.view.resetViewInsets);
        await tester.showKeyboard(find.byKey(_input));
        await type(tester, 'ab');
        await settle(tester);
        void free() {
          for (final f in <Finder>[
            find.byKey(_input),
            find.text('Salvar nick'),
          ]) {
            expect(f.hitTestable(), findsOneWidget);
            expect(
              tester.getRect(f).bottom,
              lessThanOrEqualTo(size.height - keyboard),
            );
          }
        }

        free();
        await shot(tester, '${width.toInt()}-teclado');
        await tester.tap(find.text('Salvar nick'));
        await settle(tester);
        expect(error(tester), socialErrorText(SocialFailure.nicknameInvalid));
        await tester.showKeyboard(find.byKey(_input));
        await type(tester, 'Corvo_25');
        await settle(tester);
        expect(error(tester), isNull, reason: 'mudou o texto, o erro sai');
        free();
        await shot(tester, '${width.toInt()}-teclado-corrigido');
      },
    );
  }

  group('Trocar código', () {
    Future<void> openAdd(WidgetTester tester) async {
      await openLobby(tester);
      await tapText(tester, 'Amigos');
      await tapText(tester, 'Adicionar');
    }

    testWidgets('confirma, troca o código e mantém a turma', (tester) async {
      await openAdd(tester);
      await shot(tester, 'adicionar');
      await tapText(tester, kRotateCode);
      expect(find.text(kRotateText), findsOneWidget);
      expect(server.requests.where((r) => r.method == 'POST'), isEmpty);
      await shot(tester, 'trocar-codigo');
      await tapOn(tester, find.text(kRotateCode).last);
      expect(server.lastPost.path, '/api/friends/code/rotate');
      expect(find.text(kRotated), findsOneWidget);
      expect(find.text('B8R3N-0YS5V'), findsOneWidget);
      await shot(tester, 'codigo-trocado');
      await tapOn(tester, backButton());
      expect(find.text('Luna'), findsOneWidget);
    });

    testWidgets('releitura falhou: mostra o código novo, nunca o antigo', (
      tester,
    ) async {
      await openAdd(tester);
      server.failList = 1;
      await tapText(tester, kRotateCode);
      await tapOn(tester, find.text(kRotateCode).last);
      expect(find.text('B8R3N-0YS5V'), findsOneWidget);
      expect(find.text(kStaleList), findsOneWidget);
    });

    testWidgets('recusa: avisa e o código continua', (tester) async {
      await openAdd(tester);
      server.refuse = (429, 'RATE_LIMITED');
      await tapText(tester, kRotateCode);
      await tapOn(tester, find.text(kRotateCode).last);
      expect(
        find.text(socialErrorText(SocialFailure.rateLimited)),
        findsOneWidget,
      );
      expect(find.text('K7Q2M-9XR4T'), findsOneWidget);
    });
  });
}

class _ProfileServer extends FakeSocialServer {
  Completer<RestResponse>? pending;

  @override
  Future<RestResponse> send(RestRequest r) {
    if (r.path == '/api/friends' && pending != null) return pending!.future;
    return super.send(r);
  }
}
