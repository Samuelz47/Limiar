import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/lobby/rooms.dart';
import 'package:limiar/features/profile/profile_screen.dart';
import 'package:limiar/features/table/fx/juice_settings.dart';
import 'package:limiar/features/table/widgets/leave_confirm.dart';
import 'package:limiar/features/table/widgets/settings_sheet.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/fx_fakes.dart';
import '../../support/hub_fakes.dart' show FakeTransport, snapshotFrame;
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart' show loadAppFonts, useScreen;

List<Map<String, Object?>> _threeRooms() => <Map<String, Object?>>[
  for (final r in kRooms)
    <String, Object?>{
      'tier': r.tier,
      'ante': r.ante,
      'minBuyIn': r.minBuyIn,
      'maxBuyIn': r.maxBuyIn,
      'playersOnline': 37,
    },
];

/// P-422: os ajustes abrem também fora da mesa, pelo Perfil.
void main() {
  setUpAll(loadAppFonts);

  late RecordingSfxBackend sfx;
  late RecordingMusicBackend music;
  late JuiceSettingsStore store;
  late FakeTransport transport;

  Future<void> flushMusic(WidgetTester tester) async {
    await tester.runAsync(
      () => Future<void>.delayed(const Duration(milliseconds: 10)),
    );
    await tester.pump();
  }

  Future<void> open(
    WidgetTester tester, {
    bool sound = true,
    double textScale = 1,
    Size size = const Size(360, 640),
    bool allRooms = false,
  }) async {
    SharedPreferences.setMockInitialValues(<String, Object>{
      JuiceSettingsStore.soundKey: sound,
    });
    store = JuiceSettingsStore();
    await store.load();
    sfx = RecordingSfxBackend();
    music = RecordingMusicBackend();
    transport = FakeTransport();
    final hub = HubClient(
      transport: transport,
      clock: ServerClock(),
      clockSamplesOnConnect: 0,
    );
    await hub.start();
    addTearDown(hub.dispose);
    useScreen(tester, logical: size, dpr: 2);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery(
          data: MediaQueryData.fromView(tester.view)
              .copyWith(textScaler: TextScaler.linear(textScale)),
          // o voltar do sistema precisa de uma rota para o `PopScope`
          child: WidgetsApp(
            color: const Color(0xFF000000),
            onGenerateRoute: (settings) => PageRouteBuilder<void>(
              settings: settings,
              pageBuilder: (context, animation, secondary) => LobbyFlow(
                hub: hub,
                settings: store,
                rest: authedFor(
                  allRooms
                      ? (FakeShopServer(balance: 3150)..rooms = _threeRooms())
                      : FakeShopServer(balance: 100),
                ),
                sfxBackend: sfx,
                musicBackend: music,
              ),
            ),
          ),
        ),
      ),
    );
    await tester.tap(find.byKey(const Key('lobby-profile')));
    await tester.pump();
    await flushMusic(tester);
    sfx.played.clear();
  }

  Future<void> tap(WidgetTester tester, Key key) async {
    await tester.tap(find.byKey(key));
    await tester.pump();
    // o painel sobe em 220 ms
    await tester.pump(const Duration(milliseconds: 300));
  }

  Future<bool> systemBack(WidgetTester tester) async {
    final handled = await tester.binding.handlePopRoute();
    await tester.pump();
    return handled;
  }

  testWidgets('abre pelo Perfil, muda na hora e fica guardado', (tester) async {
    await open(tester);
    expect(find.byType(SettingsSheet), findsNothing);
    await tap(tester, SettingsKeys.open);
    expect(find.byType(SettingsSheet), findsOneWidget);

    await tap(tester, SettingsKeys.vibration);
    await tap(tester, SettingsKeys.reduceMotion);
    expect(find.text('VIBRAÇÃO: DESLIGADO'), findsOneWidget);
    expect(find.text('REDUZIR MOVIMENTO: LIGADO'), findsOneWidget);
    // vale na hora, no app inteiro
    expect(
      MediaQuery.disableAnimationsOf(
        tester.element(find.byType(ProfileScreen)),
      ),
      isTrue,
    );
    await tap(tester, SettingsKeys.sound);

    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    final reopened = JuiceSettingsStore();
    await reopened.load();
    expect(
      reopened.current,
      const JuiceSettings(sound: false, vibration: false, reduceMotion: true),
    );

    await tap(tester, SettingsKeys.close);
    expect(find.byType(SettingsSheet), findsNothing);
    expect(find.byType(ProfileScreen), findsOneWidget);
  });

  testWidgets('tocar fora fecha; VOLTAR do sistema fecha antes de sair', (
    tester,
  ) async {
    await open(tester);
    await tap(tester, SettingsKeys.open);
    await tester.tapAt(const Offset(10, 10));
    await tester.pump();
    expect(find.byType(SettingsSheet), findsNothing);

    await tap(tester, SettingsKeys.open);
    expect(await systemBack(tester), isTrue);
    expect(find.byType(SettingsSheet), findsNothing);
    expect(find.byType(ProfileScreen), findsOneWidget);

    expect(await systemBack(tester), isTrue);
    expect(find.byType(ProfileScreen), findsNothing);
    expect(find.text('JOGAR'), findsOneWidget);
  });

  testWidgets('Som ligado: um sfx_ui por toque', (tester) async {
    await open(tester);
    var taps = 0;
    for (final key in <Key>[
      SettingsKeys.open,
      SettingsKeys.vibration,
      SettingsKeys.reduceMotion,
      SettingsKeys.close,
    ]) {
      await tap(tester, key);
      expect(sfx.sounds, List<Sfx>.filled(++taps, Sfx.ui), reason: '$key');
    }
  });

  testWidgets('Som desligado: mudo; o toque que liga já soa', (tester) async {
    await open(tester, sound: false);
    await tap(tester, SettingsKeys.open);
    await tap(tester, SettingsKeys.vibration);
    expect(sfx.sounds, isEmpty);
    await tap(tester, SettingsKeys.sound);
    expect(sfx.sounds, <Sfx>[Sfx.ui]);
    await tap(tester, SettingsKeys.sound);
    expect(sfx.sounds, <Sfx>[Sfx.ui]);
  });

  testWidgets('sentou com o sheet aberto: fecha, e a mesa abre o dela', (
    tester,
  ) async {
    await open(tester, size: const Size(540, 1000));
    await tap(tester, SettingsKeys.open);
    transport.push(snapshotFrame(1));
    await tester.pump();
    expect(find.byKey(const Key('table-screen')), findsOneWidget);
    expect(find.byType(SettingsSheet), findsNothing);
    await tap(tester, SettingsKeys.open);
    expect(find.byType(SettingsSheet), findsOneWidget);
  });

  for (final scale in <double>[1.0, 1.3]) {
    testWidgets('360x640, texto $scale: sem estouro', (tester) async {
      await open(tester, textScale: scale);
      expect(tester.takeException(), isNull);
      final gear = tester.getSize(find.byKey(SettingsKeys.open));
      expect(gear.shortestSide, greaterThanOrEqualTo(48));
      await tap(tester, SettingsKeys.open);
      expect(tester.takeException(), isNull);
      final sheet = tester.getRect(find.byType(SettingsSheet));
      expect(sheet.top, greaterThanOrEqualTo(0));
      expect(sheet.bottom, lessThanOrEqualTo(640));
    });
  }

  group('na mesa (P-442)', () {
    Future<void> sit(WidgetTester tester) async {
      await open(tester, size: const Size(540, 1000));
      await tester.tap(find.text('VOLTAR'));
      await tester.pump();
      transport.push(snapshotFrame(1));
      await tester.pump();
      expect(find.byKey(const Key('table-screen')), findsOneWidget);
    }

    testWidgets('voltar do sistema com o sheet aberto fecha só o sheet', (
      tester,
    ) async {
      await sit(tester);
      final sent = transport.invocations.length;
      // duas vezes: o `PopScope` volta a valer quando o sheet reabre
      for (var i = 0; i < 2; i++) {
        await tap(tester, SettingsKeys.open);
        expect(await systemBack(tester), isTrue);
        expect(find.byType(SettingsSheet), findsNothing);
        expect(find.byKey(const Key('table-screen')), findsOneWidget);
        expect(find.byKey(LeaveConfirmKeys.panel), findsNothing);
      }
      expect(transport.invocations.length, sent);
    });

    testWidgets('voltar com o sheet fechado: abre a confirmação (P-502)', (
      tester,
    ) async {
      await sit(tester);
      final sent = transport.invocations.length;
      // depois de abrir e fechar os ajustes
      await tap(tester, SettingsKeys.open);
      await tap(tester, SettingsKeys.close);
      expect(await systemBack(tester), isTrue);
      expect(find.byKey(LeaveConfirmKeys.panel), findsOneWidget);
      expect(find.byKey(const Key('table-screen')), findsOneWidget);
      expect(transport.invocations.length, sent);
    });
  });

  group('lobby em 360x640 (P-443)', () {
    final scroll = find.byKey(const Key('lobby-scroll'));
    double extent(WidgetTester tester) => tester
        .state<ScrollableState>(
          find.descendant(of: scroll, matching: find.byType(Scrollable)),
        )
        .position
        .maxScrollExtent;

    Future<void> openLobby(WidgetTester tester, double scale) async {
      await open(tester, textScale: scale, allRooms: true);
      expect(tester.takeException(), isNull);
      await tester.tap(find.text('VOLTAR'));
      await tester.pump();
    }

    void expectOnScreen(WidgetTester tester, String text) {
      final rect = tester.getRect(find.text(text));
      expect(rect.top, greaterThanOrEqualTo(0), reason: text);
      expect(rect.bottom, lessThanOrEqualTo(640), reason: text);
    }

    testWidgets('texto 1,0: cabe sem rolar', (tester) async {
      await openLobby(tester, 1.0);
      expect(extent(tester), 0);
      expect(tester.takeException(), isNull);
    });

    testWidgets('texto 1,3: sem estouro, sem cortar texto', (tester) async {
      await openLobby(tester, 1.3);
      expect(tester.takeException(), isNull);
      for (final t in <String>['JOGAR', 'Loja', 'Recompensas']) {
        expectOnScreen(tester, t);
      }
      expect(extent(tester), 0);
      // a escolha da entrada também cabe
      await tester.tap(find.text('JOGAR'));
      await tester.pump();
      expect(tester.takeException(), isNull);
      for (final t in <String>['Mínima', 'Média', 'Máxima', 'Entrar']) {
        expectOnScreen(tester, t);
      }
    });

    testWidgets('texto 1,3 com aviso de erro e fila: o pé fica na tela', (
      tester,
    ) async {
      await openLobby(tester, 1.3);
      transport.autoReply['JoinMatchmaking'] = (_) => <String, dynamic>{
        'ok': false,
        'commandId': 'c',
        'error': <String, dynamic>{'code': 'X', 'message': 'x'},
      };
      await tester.tap(find.text('JOGAR'));
      await tester.pump();
      await tester.tap(find.text('Entrar'));
      await tester.pump();
      await tester.pump();
      expect(tester.takeException(), isNull);
      expect(find.byKey(const Key('lobby-error')), findsOneWidget);
      expectOnScreen(tester, 'JOGAR');

      transport.autoReply['JoinMatchmaking'] = (_) => <String, dynamic>{
        'ok': true,
        'commandId': 'c',
        'stateVersion': 1,
        'error': null,
      };
      await tester.tap(find.text('JOGAR'));
      await tester.pump();
      await tester.tap(find.text('Entrar'));
      await tester.pump();
      await tester.pump();
      expect(tester.takeException(), isNull);
      expectOnScreen(tester, 'Sair da fila');
    });
  });

  group('Música no sheet (D-305)', () {
    testWidgets('liga/desliga e persiste sem desligar o Som nem os efeitos', (
      tester,
    ) async {
      await open(tester);
      expect(music.playing, isTrue);
      await tap(tester, SettingsKeys.open);
      await tap(tester, SettingsKeys.music);
      await flushMusic(tester);
      expect(find.text('SOM: LIGADO'), findsOneWidget);
      expect(find.text('MÚSICA: DESLIGADO'), findsOneWidget);
      expect(music.playing, isFalse);
      expect(sfx.sounds, <Sfx>[Sfx.ui, Sfx.ui]);

      final reopened = JuiceSettingsStore();
      await reopened.load();
      expect(reopened.current, const JuiceSettings(music: false));

      await tap(tester, SettingsKeys.music);
      await flushMusic(tester);
      expect(find.text('MÚSICA: LIGADO'), findsOneWidget);
      expect(music.playing, isTrue);
    });

    testWidgets('Som desligado pausa a trilha e preserva Música ligada', (
      tester,
    ) async {
      await open(tester);
      expect(music.playing, isTrue);
      await tap(tester, SettingsKeys.open);
      await tap(tester, SettingsKeys.sound);
      await flushMusic(tester);
      expect(find.text('SOM: DESLIGADO'), findsOneWidget);
      expect(find.text('MÚSICA: LIGADO'), findsOneWidget);
      expect(music.playing, isFalse);

      await tap(tester, SettingsKeys.sound);
      await flushMusic(tester);
      expect(find.text('SOM: LIGADO'), findsOneWidget);
      expect(find.text('MÚSICA: LIGADO'), findsOneWidget);
      expect(music.playing, isTrue);
    });

    testWidgets(
      'Música desligada permanece desligada quando Som desliga e religa',
      (tester) async {
        await open(tester);
        await tap(tester, SettingsKeys.open);
        await tap(tester, SettingsKeys.music);
        await flushMusic(tester);
        expect(music.playing, isFalse);
        sfx.played.clear();

        await tap(tester, SettingsKeys.sound);
        await flushMusic(tester);
        expect(music.playing, isFalse);
        expect(sfx.sounds, isEmpty);

        await tap(tester, SettingsKeys.sound);
        await flushMusic(tester);
        expect(find.text('MÚSICA: DESLIGADO'), findsOneWidget);
        expect(music.playing, isFalse);
        expect(sfx.sounds, <Sfx>[Sfx.ui]);
      },
    );

    testWidgets(
      'abre com Som desligado: trilha muda mesmo mudando Música, e ao religar Som respeita Música',
      (tester) async {
        await open(tester, sound: false);
        expect(music.calls, isEmpty);
        await tap(tester, SettingsKeys.open);
        expect(find.text('SOM: DESLIGADO'), findsOneWidget);
        expect(find.text('MÚSICA: LIGADO'), findsOneWidget);

        await tap(tester, SettingsKeys.music);
        await flushMusic(tester);
        expect(find.text('MÚSICA: DESLIGADO'), findsOneWidget);
        expect(music.calls, isEmpty);
        expect(sfx.sounds, isEmpty);

        final reopened = JuiceSettingsStore();
        await reopened.load();
        expect(
          reopened.current,
          const JuiceSettings(sound: false, music: false),
        );

        await tap(tester, SettingsKeys.sound);
        await flushMusic(tester);
        expect(music.calls, isEmpty);
        expect(sfx.sounds, <Sfx>[Sfx.ui]);
      },
    );
  });
}
