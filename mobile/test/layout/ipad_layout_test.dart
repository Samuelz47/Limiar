import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/content_width.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/core/auth/auth_gate.dart';
import 'package:limiar/core/auth/store_platform.dart';
import 'package:limiar/core/lifecycle/terminal_screen.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/profile/account_panel.dart';
import 'package:limiar/features/profile/licenses_screen.dart';
import 'package:limiar/features/rewards/rewards_controller.dart';
import 'package:limiar/features/rewards/rewards_screen.dart';
import 'package:limiar/features/table/fx/haptics.dart';
import 'package:limiar/features/table/layout/table_top_bar.dart';
import 'package:limiar/features/table/state/table_reducer.dart' show TablePhases;
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/widgets/action_bar.dart';
import 'package:limiar/features/table/widgets/leave_confirm.dart';

import '../support/account_fakes.dart';
import '../support/action_harness.dart';
import '../support/fx_fakes.dart';
import '../support/hub_fakes.dart';
import '../support/rewards_fakes.dart';
import '../support/shop_fakes.dart';
import '../support/table_harness.dart';

/// M4-T42: todas as telas no iPad em retrato (`docs/05` §4.7), 13", 11" e mini, texto 1,0 e 1,3.
/// Cada caso falha com qualquer overflow ou exceção. Os goldens são do 13" com texto 1,0.
void main() {
  setUpAll(loadAppFonts);

  const safe = EdgeInsets.only(top: 24, bottom: 20);
  const screens = <(String, Size)>[
    ('13', Size(1032, 1376)),
    ('11', Size(834, 1210)),
    ('mini', Size(744, 1133)),
  ];

  Future<void> check(WidgetTester tester, {String? golden}) async {
    await tester.runAsync(() async {
      for (final e in find.byType(Image).evaluate().toList()) {
        await precacheImage((e.widget as Image).image, e);
      }
    });
    await tester.pump(const Duration(milliseconds: 400));
    final ex = tester.takeException();
    if (ex is FlutterError) debugPrint(ex.toStringDeep());
    expect(tester.takeException(), isNull);
    if (golden != null) {
      await expectLater(
        find.byType(Directionality).first,
        matchesGoldenFile('goldens/ipad13_$golden.png'),
      );
    }
  }

  /// O conteúdo de menu não passa de [kMaxContentWidthDp] e fica centrado.
  void expectCentered(WidgetTester tester, Finder finder) {
    final rect = tester.getRect(finder);
    final width = tester.view.physicalSize.width / tester.view.devicePixelRatio;
    expect(rect.width, lessThanOrEqualTo(kMaxContentWidthDp));
    expect(rect.center.dx, closeTo(width / 2, 1));
  }

  for (final (name, size) in screens) {
    for (final textScale in <double>[1.0, 1.3]) {
      final label = 'iPad $name, texto $textScale';
      final goldens = name == '13' && textScale == 1.0;
      void screen(WidgetTester tester) => useScreen(
        tester,
        logical: size,
        dpr: 2,
        safe: safe,
        textScale: textScale,
      );

      testWidgets('lobby, loja e perfil: $label', (tester) async {
        screen(tester);
        final hub = HubClient(
          transport: FakeTransport(),
          clock: ServerClock(),
          clockSamplesOnConnect: 0,
        );
        await hub.start();
        addTearDown(hub.dispose);
        final server = FakeShopServer(balance: 3150);
        final harness = AccountHarness(entry: StoreEntry.declined);
        addTearDown(harness.account.dispose);
        await harness.load();
        await tester.pumpWidget(
          Directionality(
            textDirection: TextDirection.ltr,
            child: Builder(
              builder: (context) => MediaQuery.fromView(
                view: View.of(context),
                child: LobbyFlow(
                  hub: hub,
                  rest: authedFor(server),
                  account: harness.account,
                ),
              ),
            ),
          ),
        );
        Future<void> settle() async {
          await tester.runAsync(() => Future<void>.delayed(Duration.zero));
          await tester.pump();
        }

        Future<void> tap(Finder f) async {
          await tester.tap(f);
          await settle();
          await settle();
        }

        await settle();
        expectCentered(tester, find.byKey(const Key('lobby-scroll')));
        await check(tester, golden: goldens ? 'lobby' : null);
        await tap(find.text('Loja'));
        await check(tester, golden: goldens ? 'loja' : null);
        for (final tab in <String>['Versos', 'Avatares']) {
          await tap(find.text(tab));
          await check(tester);
          if (tab != 'Versos') continue;
          // D-244: a prévia tinha 96 dp de altura e achatava a carta, que no iPad tem 160.
          final back = tester.getSize(
            find.byKey(const Key('preview-back_waves')),
          );
          expect(back.height / back.width, closeTo(40 / 28, 0.01));
        }
        await tap(find.byKey(const Key('scene-back')));
        await tap(find.byKey(const Key('lobby-profile')));
        expectCentered(tester, find.byKey(kAccountPanelKey));
        await check(tester, golden: goldens ? 'perfil' : null);
        await tap(find.bySemanticsLabel('Ajustes'));
        await check(tester);
      });

      testWidgets('recompensas e licenças: $label', (tester) async {
        screen(tester);
        final rewards = RewardsController(
          api: FakeRewardsApi()..statuses.add(status()),
          clock: ServerClock(localNow: () => kRewardsResetMs - 3600000),
          sfx: SfxService(backend: RecordingSfxBackend()),
          haptics: Haptics(RecordingHaptics()),
        );
        addTearDown(rewards.dispose);
        await tester.pumpWidget(
          screenHarness(RewardsScreen(controller: rewards, onBack: () {})),
        );
        await tester.pump();
        expectCentered(tester, find.text('Resgatar +300'));
        await check(tester, golden: goldens ? 'recompensas' : null);
        await tester.pumpWidget(screenHarness(LicensesScreen(onBack: () {})));
        await tester.runAsync(() => Future<void>.delayed(Duration.zero));
        await tester.pump();
        await check(tester);
      });

      testWidgets('avisos de tela cheia: $label', (tester) async {
        screen(tester);
        await tester.pumpWidget(
          screenHarness(
            TerminalScreen(
              reason: HubCloseReason.sessionReplaced,
              onResume: () {},
            ),
          ),
        );
        expectCentered(tester, find.byKey(kTerminalActionKey));
        await check(tester);
        await tester.pumpWidget(
          screenHarness(
            AuthNoticeScreen(
              title: kSessionLostTitle,
              text: kSessionLostText,
              action: kSessionLostAction,
              onAction: () {},
            ),
          ),
        );
        expectCentered(tester, find.byKey(kAuthNoticeActionKey));
        await check(tester);
      });

      final cases = <(String, TableState Function(), Finder? Function())>[
        ('escolha', choosingState, () => null),
        (
          'aposta',
          () => myTurn(bettingState(), phase: 'Betting', legal: kLegalCall),
          () => find.byKey(ActionKeysUi.bet),
        ),
        (
          'mesa6',
          () => withPlayers(
            myTurn(hitOrStayState(), phase: 'HitOrStay', legal: kLegalHit),
            6,
          ),
          () => null,
        ),
        (
          'premiado',
          () {
            final s = stateAfter('04-aposta-call-compra', 43);
            return s.copyWith(
              view: s.view.copyWith(
                phase: TablePhases.payout,
                leaveAfterHand: null,
              ),
            );
          },
          () => find.byKey(kTableBackKey),
        ),
        (
          'recompra',
          () {
            final base = bettingState();
            return base.copyWith(
              view: base.view.copyWith(phase: 'WaitingForPlayers', turn: null),
              rebuyOffer: const RebuyOfferPayload(
                deadline: 1796320816200,
                min: 200,
                max: 1000,
                walletBalance: 3150,
              ),
            );
          },
          () => null,
        ),
      ];
      for (final (caseName, build, tapTarget) in cases) {
        testWidgets('mesa $caseName: $label', (tester) async {
          screen(tester);
          await tester.pumpWidget(
            actionHarness(
              state: build(),
              commands: FakeCommands(),
              onLeave: () {},
            ),
          );
          await check(tester, golden: goldens ? 'mesa_$caseName' : null);
          final target = tapTarget();
          if (target == null) return;
          // abre o sheet de aposta ou a confirmação de sair por cima
          await tester.tap(target);
          await tester.pump();
          await check(tester);
          if (caseName == 'premiado') {
            expectCentered(tester, find.byKey(LeaveConfirmKeys.panel));
          }
        });
      }
    }
  }
}
