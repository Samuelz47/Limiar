import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/table/fx/juice_settings.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/fx_fakes.dart';
import '../../support/hub_fakes.dart';
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart' show loadAppFonts;

/// P-46: `sfx_ui` nos botões do lobby.
void main() {
  setUpAll(loadAppFonts);

  Future<RecordingSfxBackend> open(
    WidgetTester tester, {
    required bool sound,
  }) async {
    SharedPreferences.setMockInitialValues(<String, Object>{
      JuiceSettingsStore.soundKey: sound,
    });
    final store = JuiceSettingsStore();
    await store.load();
    final transport = FakeTransport();
    final ack = <String, dynamic>{
      'ok': true,
      'commandId': 'c',
      'stateVersion': 1,
      'error': null,
    };
    transport.autoReply['JoinMatchmaking'] = (_) => ack;
    transport.autoReply['CancelMatchmaking'] = (_) => ack;
    final hub = HubClient(
      transport: transport,
      clock: ServerClock(),
      clockSamplesOnConnect: 0,
    );
    await hub.start();
    addTearDown(hub.dispose);
    final backend = RecordingSfxBackend();
    tester.view
      ..devicePixelRatio = 1
      ..physicalSize = const Size(540, 1000);
    addTearDown(tester.view.reset);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery.fromView(
          view: tester.view,
          child: LobbyFlow(
            hub: hub,
            settings: store,
            rest: authedFor(FakeShopServer(balance: 100)),
            sfxBackend: backend,
          ),
        ),
      ),
    );
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
    return backend;
  }

  Future<void> tap(WidgetTester tester, String text) async {
    await tester.tap(find.text(text));
    await tester.pump();
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
  }

  /// Cada botão do lobby, na ordem, voltando ao lobby quando abre outra tela.
  Future<int> tapAll(WidgetTester tester) async {
    for (final t in <String>['Intermediária', 'MEIO', 'JOGAR', 'CANCELAR']) {
      await tap(tester, t);
    }
    for (final t in <String>['PRÊMIOS', 'LOJA', 'PERFIL']) {
      await tap(tester, t);
      // o VOLTAR da tela interna não é botão do lobby
      await tap(tester, 'VOLTAR');
    }
    return 7;
  }

  testWidgets('Som ligado: um sfx_ui por toque', (tester) async {
    final backend = await open(tester, sound: true);
    final taps = await tapAll(tester);
    expect(backend.sounds, List<Sfx>.filled(taps, Sfx.ui));
  });

  testWidgets('Som desligado: nenhum', (tester) async {
    final backend = await open(tester, sound: false);
    await tapAll(tester);
    expect(backend.sounds, isEmpty);
  });
}
