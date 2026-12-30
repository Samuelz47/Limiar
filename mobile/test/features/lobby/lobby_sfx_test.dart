import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/buy_in_picker.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/table/fx/juice_settings.dart';
import 'package:limiar/features/table/widgets/settings_sheet.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/fx_fakes.dart';
import '../../support/hub_fakes.dart';
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart' show loadAppFonts;
import 'back_button.dart';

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

  Future<void> tap(WidgetTester tester, Finder target) async {
    await tester.tap(target);
    await tester.pump();
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
  }

  /// Cada botão do lobby, na ordem, voltando ao lobby quando abre outra tela.
  Future<int> tapAll(WidgetTester tester) async {
    final targets = <Finder>[
      find.byKey(const Key('lobby-range-next')),
      find.text('JOGAR'),
      find.text('Média'),
      find.byKey(BuyInPickerKeys.more),
      find.byKey(BuyInPickerKeys.close),
      find.text('JOGAR'),
      find.text('Entrar'),
      find.text('Sair da fila'),
      find.byKey(const Key('lobby-settings')),
    ];
    for (final t in targets) {
      await tap(tester, t);
    }
    // o sheet entra deslizando; o fechar dele também toca
    await tester.pump(const Duration(milliseconds: 500));
    await tap(tester, find.byKey(SettingsKeys.close));
    await tester.pump(const Duration(milliseconds: 500));
    final pages = <Finder>[
      find.text('Recompensas'),
      find.text('Loja'),
      find.byKey(const Key('lobby-profile')),
    ];
    for (final t in pages) {
      await tap(tester, t);
      // o voltar da tela interna não é botão do lobby
      await tap(tester, backButton());
    }
    return targets.length + 1 + pages.length;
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
