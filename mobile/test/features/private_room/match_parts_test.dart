import 'dart:async';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/rendering.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/content_width.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/scenery.dart';
import 'package:limiar/features/lobby/clareira.dart';
import 'package:limiar/features/private_room/match_parts.dart';
import 'package:limiar/features/shop/clareira_kit.dart';

import '../../support/table_harness.dart'
    show loadAppFonts, settleImages, useScreen;

/// Pasta das capturas: `--dart-define=MATCH_SHOTS=<pasta>`. Sem ela, nada é gravado.
const _shots = String.fromEnvironment('MATCH_SHOTS');

Future<void> _nothing() async {}

const _people = [
  MatchPerson(
    name: 'Corvo',
    confirmed: true,
    avatarSku: 'avatar_owl',
    isYou: true,
  ),
  MatchPerson(name: 'Luna', confirmed: true, avatarSku: 'avatar_cat'),
  MatchPerson(
    name: 'Intermediaria_99',
    confirmed: false,
    avatarSku: 'avatar_wolf',
  ),
  MatchPerson(name: 'Jogador sem nick', confirmed: false),
];

Widget _entry({
  MatchAction onConfirm = _nothing,
  MatchAction onDecline = _nothing,
  bool bots = true,
  bool sending = false,
  String? error,
}) => MatchEntryConfirm(
  buyIn: 200,
  balance: 12599,
  withBots: bots,
  onConfirm: onConfirm,
  onDecline: onDecline,
  sending: sending,
  error: error,
);

Widget _wait({MatchAction onCancel = _nothing, String? error}) =>
    MatchConfirmationsWait(
      people: _people,
      deadline: 'Faltam 25 segundos para todos confirmarem.',
      onCancel: onCancel,
      error: error,
    );

void main() {
  setUpAll(loadAppFonts);

  /// A mesma moldura das telas da sala: cenário, barra e conteúdo que rola.
  Future<void> open(
    WidgetTester t,
    Widget piece, {
    String title = 'Sala de espera',
    Widget? popup,
    Size size = const Size(360, 800),
    double scale = 1,
  }) async {
    useScreen(t, logical: size, dpr: 2, textScale: scale);
    t.platformDispatcher.accessibilityFeaturesTestValue =
        const FakeAccessibilityFeatures(disableAnimations: true);
    addTearDown(t.platformDispatcher.clearAccessibilityFeaturesTestValue);
    await t.pumpWidget(
      RepaintBoundary(
        key: const Key('shot'),
        child: WidgetsApp(
          color: const Color(0xff000000),
          debugShowCheckedModeBanner: false,
          pageRouteBuilder: <T>(settings, builder) => PageRouteBuilder<T>(
            settings: settings,
            pageBuilder: (context, a, b) => builder(context),
          ),
          home: PixelGrid(
            child: Stack(
              fit: StackFit.expand,
              children: [
                const ColoredBox(color: Clareira.night),
                const Scenery(scene: 'forest'),
                SafeArea(
                  child: ContentWidth(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: [
                        ColoredBox(
                          color: Clareira.night.withAlpha(0xAE),
                          child: SceneBar(title: title, onBack: () {}),
                        ),
                        Expanded(
                          child: SingleChildScrollView(
                            padding: const EdgeInsets.all(16),
                            child: piece,
                          ),
                        ),
                      ],
                    ),
                  ),
                ),
                ?popup,
              ],
            ),
          ),
        ),
      ),
    );
    await settleImages(t);
  }

  Future<void> shot(WidgetTester t, String name) async {
    if (_shots.isEmpty) return;
    await t.runAsync(() async {
      final box = t.renderObject<RenderRepaintBoundary>(
        find.byKey(const Key('shot')),
      );
      final image = await box.toImage(pixelRatio: 2);
      final png = await image.toByteData(format: ui.ImageByteFormat.png);
      File('$_shots/$name.png')
        ..createSync(recursive: true)
        ..writeAsBytesSync(png!.buffer.asUint8List());
    });
  }

  final pieces = <String, ({Widget piece, Widget? popup, String title})>{
    'entrada': (piece: _entry(), popup: null, title: 'Confirmar entrada'),
    'entrada-sem-bots': (
      piece: _entry(bots: false),
      popup: null,
      title: 'Confirmar entrada',
    ),
    'entrada-enviando': (
      piece: _entry(sending: true),
      popup: null,
      title: 'Confirmar entrada',
    ),
    'entrada-erro': (
      piece: _entry(error: 'A sala mudou. Confira e confirme de novo.'),
      popup: null,
      title: 'Confirmar entrada',
    ),
    'espera': (piece: _wait(), popup: null, title: 'Sala de espera'),
    'espera-erro': (
      piece: _wait(error: 'Sem conexão. Tente de novo.'),
      popup: null,
      title: 'Sala de espera',
    ),
    'fim': (
      piece: const MatchEnded(
        returned: 1340,
        onRoom: _nothing,
        onLobby: _nothing,
      ),
      popup: null,
      title: 'Partida entre amigos',
    ),
    'fim-sem-sala': (
      piece: const MatchEnded(returned: 0, onLobby: _nothing),
      popup: null,
      title: 'Partida entre amigos',
    ),
    'aviso': (
      piece: const SizedBox.shrink(),
      popup: MatchClosedNotice(
        reason: 'O jogo entrou em manutenção.',
        onClose: () {},
      ),
      title: 'Mesa privada',
    ),
  };

  for (final size in const [Size(320, 568), Size(360, 800), Size(768, 1024)]) {
    for (final scale in [1.0, 1.3]) {
      for (final MapEntry(key: name, value: p) in pieces.entries) {
        final id = '${name}_${size.width.toInt()}_${scale.toStringAsFixed(1)}';
        testWidgets('sem estouro e com alvos de 48 dp: $id', (t) async {
          await open(
            t,
            p.piece,
            title: p.title,
            popup: p.popup,
            size: size,
            scale: scale,
          );
          expect(t.takeException(), isNull);
          await shot(t, id);
          for (final finder in [
            find.byType(StoneButton),
            if (p.popup != null) find.byType(ClareiraTap),
          ]) {
            for (final e in finder.evaluate()) {
              expect(e.size!.height, greaterThanOrEqualTo(48));
              expect(e.size!.width, greaterThanOrEqualTo(48));
            }
          }
          // Tudo fica ao alcance, rolando quando não cabe.
          final last = find.byType(StoneButton).last;
          await t.ensureVisible(last);
          await t.pumpAndSettle();
          expect(t.getRect(last).bottom, lessThanOrEqualTo(size.height));
          expect(last.hitTestable(), findsOneWidget);
        });
      }
    }
  }

  testWidgets('entrada mostra custo, saldo e o aviso de bots só com bots', (
    t,
  ) async {
    await open(t, _entry());
    expect(find.text('200 fichas saem do seu saldo'), findsOneWidget);
    expect(find.text('Seu saldo: 12.599 fichas'), findsOneWidget);
    expect(
      find.text(
        'A mesa será completada com bots, que usam apelidos comuns como os '
        'dos jogadores.',
      ),
      findsOneWidget,
    );
    await open(t, _entry(bots: false));
    expect(find.text(kMatchBotsNotice), findsNothing);
  });

  testWidgets('toque duplo confirma uma vez e trava o desistir até acabar', (
    t,
  ) async {
    var confirmed = 0;
    var declined = 0;
    var request = Completer<void>();
    await open(
      t,
      _entry(
        onConfirm: () {
          confirmed++;
          return request.future;
        },
        onDecline: () async => declined++,
      ),
    );
    // Os toques chegam no mesmo quadro, antes de qualquer redesenho.
    await t.tap(find.text('Confirmar entrada'));
    await t.tap(find.text('Confirmar entrada'));
    await t.tap(find.text('Desistir'));
    await t.pump();
    expect(find.text('Enviando...'), findsOneWidget);
    await t.tap(find.text('Enviando...'));
    await t.tap(find.text('Desistir'));
    await t.pump();
    expect((confirmed, declined), (1, 0));

    request.complete();
    await t.pumpAndSettle();
    request = Completer<void>()..complete();
    await t.tap(find.text('Confirmar entrada'));
    await t.pumpAndSettle();
    await t.tap(find.text('Desistir'));
    await t.pumpAndSettle();
    expect((confirmed, declined), (2, 1));
  });

  testWidgets('enviando por fora também trava os dois botões', (t) async {
    var calls = 0;
    Future<void> call() async => calls++;
    await open(t, _entry(sending: true, onConfirm: call, onDecline: call));
    await t.tap(find.text('Enviando...'));
    await t.tap(find.text('Desistir'));
    await t.pump();
    expect(calls, 0);
  });

  testWidgets('a peça pode sair da tela com o pedido em andamento', (t) async {
    final request = Completer<void>();
    await open(t, _entry(onConfirm: () => request.future));
    await t.tap(find.text('Confirmar entrada'));
    await t.pump();
    await open(t, _wait());
    request.complete();
    await t.pumpAndSettle();
    expect(t.takeException(), isNull);
  });

  testWidgets('espera diz quem confirmou e cancela uma vez', (t) async {
    final request = Completer<void>();
    var cancelled = 0;
    await open(
      t,
      _wait(
        onCancel: () {
          cancelled++;
          return request.future;
        },
      ),
    );
    expect(find.text('Você · Confirmou'), findsOneWidget);
    expect(find.text('Confirmou'), findsOneWidget);
    expect(find.text('Aguardando'), findsNWidgets(2));
    expect(find.textContaining('Faltam 25 segundos'), findsOneWidget);
    await t.tap(find.text('Cancelar'));
    await t.tap(find.text('Cancelar'));
    await t.pump();
    expect(cancelled, 1);
    request.complete();
    await t.pumpAndSettle();
  });

  testWidgets('fim mostra o valor recebido e leva à sala ou ao lobby', (
    t,
  ) async {
    final went = <String>[];
    await open(
      t,
      MatchEnded(
        returned: 1340,
        onRoom: () async => went.add('sala'),
        onLobby: () async => went.add('lobby'),
      ),
    );
    expect(find.text('1.340 fichas voltaram ao seu saldo'), findsOneWidget);
    await t.tap(find.text('Voltar para a sala'));
    await t.pumpAndSettle();
    await t.tap(find.text('Ir para o lobby'));
    await t.pumpAndSettle();
    expect(went, ['sala', 'lobby']);

    await open(t, const MatchEnded(returned: 1, onLobby: _nothing));
    expect(find.text('1 ficha voltou ao seu saldo'), findsOneWidget);
    expect(find.text('Voltar para a sala'), findsNothing);
  });

  testWidgets('aviso mostra o motivo e fecha nos dois botões', (t) async {
    var closed = 0;
    await open(
      t,
      const SizedBox.shrink(),
      popup: MatchClosedNotice(
        reason: 'Ficou pouca gente na mesa.',
        onClose: () => closed++,
      ),
    );
    expect(find.text(MatchClosedNotice.title), findsOneWidget);
    expect(find.text('Ficou pouca gente na mesa.'), findsOneWidget);
    await t.tap(find.text('Entendi'));
    await t.tap(find.bySemanticsLabel('Fechar'));
    expect(closed, 2);
  });

  group('leitor de tela', () {
    testWidgets('botões, estado enviando e erro anunciado', (t) async {
      final handle = t.ensureSemantics();
      await open(t, _entry(error: 'Não deu certo agora.'));
      expect(
        t.getSemantics(find.bySemanticsLabel('Confirmar entrada').last),
        isSemantics(
          isButton: true,
          hasEnabledState: true,
          isEnabled: true,
          hasTapAction: true,
        ),
      );
      expect(
        t.getSemantics(find.text('Não deu certo agora.')),
        isSemantics(label: 'Não deu certo agora.', isLiveRegion: true),
      );
      await open(t, _entry(sending: true));
      for (final label in ['Enviando...', 'Desistir']) {
        expect(
          t.getSemantics(find.bySemanticsLabel(label)),
          isSemantics(
            isButton: true,
            hasEnabledState: true,
            isEnabled: false,
            hasTapAction: false,
          ),
        );
      }
      handle.dispose();
    });

    testWidgets('nome e situação lidos juntos; prazo não é anunciado', (
      t,
    ) async {
      final handle = t.ensureSemantics();
      await open(t, _wait());
      expect(find.bySemanticsLabel('Luna\nConfirmou'), findsOneWidget);
      expect(
        find.bySemanticsLabel('Intermediaria_99\nAguardando'),
        findsOneWidget,
      );
      expect(
        t.getSemantics(find.textContaining('Faltam 25')),
        isSemantics(isLiveRegion: false),
      );
      handle.dispose();
    });

    testWidgets('fim e aviso são anunciados, e o aviso cobre a tela', (
      t,
    ) async {
      final handle = t.ensureSemantics();
      await open(t, const MatchEnded(returned: 200, onLobby: _nothing));
      expect(
        t.getSemantics(find.text('200 fichas voltaram ao seu saldo')),
        isSemantics(isLiveRegion: true),
      );
      await open(
        t,
        _entry(),
        popup: MatchClosedNotice(reason: 'Manutenção.', onClose: () {}),
      );
      expect(
        t.getSemantics(find.text('Manutenção.')),
        isSemantics(isLiveRegion: true),
      );
      expect(find.semantics.byLabel('Entendi'), findsOne);
      expect(find.semantics.byLabel('Confirmar entrada'), findsNothing);
      handle.dispose();
    });
  });
}
