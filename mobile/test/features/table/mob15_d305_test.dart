import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_controller.dart';
import 'package:limiar/features/table/fx/fx_overlay.dart';
import 'package:limiar/features/table/fx/haptics.dart';
import 'package:limiar/features/table/fx/juice_cues.dart';
import 'package:limiar/features/table/fx/juice_settings.dart';
import 'package:limiar/features/table/fx/pop_digits.dart';
import 'package:limiar/features/table/layout/hand_banners.dart';
import 'package:limiar/features/table/layout/seat_tags.dart';
import 'package:limiar/features/table/layout/table_clock.dart';
import 'package:limiar/features/table/layout/table_layout.dart';
import 'package:limiar/features/table/layout/table_screen.dart';
import 'package:limiar/features/table/layout/table_top_bar.dart';
import 'package:limiar/features/table/layout/turn_strip.dart';
import 'package:limiar/features/table/state/table_commands.dart';
import 'package:limiar/features/table/state/table_reducer.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/state/table_store.dart';
import 'package:limiar/features/table/widgets/leave_confirm.dart';

import '../../support/action_harness.dart';
import '../../support/fx_fakes.dart';
import '../../support/hub_fakes.dart';
import '../../support/table_harness.dart';

const String _kTableId = 't-mob15';
const String _kHandId = 'h-mob15-1';
const int _kNow = 1796320855000;

EventEnvelope _env(
  String type,
  ServerEventPayload payload, {
  int version = 1,
  String? handId = _kHandId,
  int serverTime = _kNow,
}) => EventEnvelope(
  type: type,
  tableId: _kTableId,
  handId: handId,
  stateVersion: version,
  serverTime: serverTime,
  payload: payload,
);

List<SeatDto> _fourSeats({
  int stack0 = 580,
  int stack1 = 540,
  int stack2 = 740,
  int stack3 = 580,
  bool showdownOpen = false,
  bool forfeit = false,
}) => <SeatDto>[
  SeatDto(
    seat: 0,
    status: forfeit ? SeatStatus.folded : SeatStatus.stayed,
    playerId: 'p0',
    displayName: 'Nuvem',
    stack: stack0,
    roundContrib: 0,
    handContrib: 0,
    isYou: false,
    cards: forfeit
        ? const <CardDto>[]
        : showdownOpen
        ? const <CardDto>[
            PublicCardDto(value: 2, origin: CardOrigin.reveal),
            PublicCardDto(value: 3, origin: CardOrigin.showdown),
            PublicCardDto(value: 1, origin: CardOrigin.showdown),
            PublicCardDto(value: 2, origin: CardOrigin.hit),
          ]
        : const <CardDto>[
            HiddenCardDto(),
            HiddenCardDto(),
            PublicCardDto(value: 2, origin: CardOrigin.reveal),
          ],
  ),
  SeatDto(
    seat: 1,
    status: SeatStatus.folded,
    playerId: 'p1',
    displayName: 'Trevo',
    stack: stack1,
    roundContrib: 0,
    handContrib: 0,
    isYou: false,
    cards: const <CardDto>[],
  ),
  SeatDto(
    seat: 2,
    status: SeatStatus.folded,
    playerId: 'p2',
    displayName: 'Pipa',
    stack: stack2,
    roundContrib: 0,
    handContrib: 0,
    isYou: false,
    cards: const <CardDto>[],
  ),
  SeatDto(
    seat: 3,
    status: SeatStatus.stayed,
    playerId: 'p3',
    displayName: 'Você',
    stack: stack3,
    roundContrib: 0,
    handContrib: 0,
    isYou: true,
    cards: const <CardDto>[
      OwnCardDto(value: 1, slot: 0, faceUp: true),
      OwnCardDto(value: 2, slot: 1, faceUp: true),
      OwnCardDto(value: 4, slot: 2, origin: CardOrigin.reveal, faceUp: true),
      PublicCardDto(value: 2, origin: CardOrigin.hit),
    ],
  ),
  const SeatDto(seat: 4, status: SeatStatus.empty),
  const SeatDto(seat: 5, status: SeatStatus.empty),
];

List<HandResultDto> _winResults() => const <HandResultDto>[
  HandResultDto(
    seat: 0,
    contributed: 120,
    received: 0,
    net: -120,
    stackBeforePayout: 580,
    outcome: 'Loss',
  ),
  HandResultDto(
    seat: 1,
    contributed: 60,
    received: 0,
    net: -60,
    stackBeforePayout: 540,
    outcome: 'Fold',
  ),
  HandResultDto(
    seat: 2,
    contributed: 60,
    received: 0,
    net: -60,
    stackBeforePayout: 740,
    outcome: 'Fold',
  ),
  HandResultDto(
    seat: 3,
    contributed: 120,
    received: 360,
    net: 240,
    stackBeforePayout: 580,
    outcome: 'Win',
  ),
];

List<HandResultDto> _splitProfitResults() => const <HandResultDto>[
  HandResultDto(
    seat: 0,
    contributed: 120,
    received: 180,
    net: 60,
    stackBeforePayout: 580,
    outcome: 'Split',
  ),
  HandResultDto(
    seat: 1,
    contributed: 60,
    received: 0,
    net: -60,
    stackBeforePayout: 540,
    outcome: 'Fold',
  ),
  HandResultDto(
    seat: 2,
    contributed: 60,
    received: 0,
    net: -60,
    stackBeforePayout: 740,
    outcome: 'Fold',
  ),
  HandResultDto(
    seat: 3,
    contributed: 120,
    received: 180,
    net: 60,
    stackBeforePayout: 580,
    outcome: 'Split',
  ),
];

EventEnvelope _snapshot({
  required String phase,
  int version = 10,
  List<SeatDto>? seats,
  HandEndingDto? ending,
  List<HandResultDto>? results,
  bool? leaveAfterHand = false,
  String? handId = _kHandId,
}) => _env(
  'TableSnapshot',
  TableSnapshotPayload(
    protocolVersion: 1,
    tier: 'rookie',
    ante: 10,
    phase: phase,
    step: null,
    buttonSeat: 0,
    handNumber: 1,
    limit: 10,
    deckCount: 16,
    yourSeat: 3,
    seats: seats ?? _fourSeats(showdownOpen: phase == TablePhases.showdown || phase == TablePhases.payout),
    pots: const <PotDto>[PotDto(index: 0, amount: 360, eligibleSeats: <int>[0, 3])],
    turn: null,
    reveal: null,
    currentBet: 0,
    ending: ending,
    results: results,
    leaveAfterHand: leaveAfterHand,
  ),
  version: version,
  handId: handId,
);

class _Mob15Rig {
  _Mob15Rig() {
    clock = ServerClock(localNow: () => nowMs);
  }

  int nowMs = _kNow;
  late final ServerClock clock;
  final StreamController<EventEnvelope> events =
      StreamController<EventEnvelope>(sync: true);
  final RecordingSfxBackend sfx = RecordingSfxBackend();
  final RecordingHaptics haptics = RecordingHaptics();
  final FakeCommands commands = FakeCommands();
  final List<String> settledLeaves = <String>[];
  int legacyLeaves = 0;

  Future<void> mount(
    WidgetTester tester, {
    Size size = const Size(360, 640),
    double dpr = 2,
    double textScale = 1.0,
    bool sound = true,
    bool reduceMotion = false,
  }) async {
    useScreen(tester, logical: size, dpr: dpr, textScale: textScale);
    await tester.pumpWidget(
      ProviderScope(
        overrides: [
          tableEventsProvider.overrideWithValue(events.stream),
          serverClockProvider.overrideWithValue(clock),
          sfxBackendProvider.overrideWithValue(sfx),
          hapticsSinkProvider.overrideWithValue(haptics),
          tableCommandsProvider.overrideWithValue(commands),
        ],
        child: Directionality(
          textDirection: TextDirection.ltr,
          child: Builder(
            builder: (context) => MediaQuery.fromView(
              view: View.of(context),
              child: PixelGrid(
                child: TableScreen(
                  onLeave: () => legacyLeaves++,
                  onLeaveSettledHand: settledLeaves.add,
                ),
              ),
            ),
          ),
        ),
      ),
    );
    final c = ProviderScope.containerOf(
      tester.element(find.byType(TableScreen)),
    );
    c.read(juiceSettingsProvider.notifier).setSound(sound);
    c.read(juiceSettingsProvider.notifier).setReduceMotion(reduceMotion);
    await tester.pump();
  }

  Future<void> close(WidgetTester tester) async {
    await tester.pumpWidget(const SizedBox.shrink());
  }
}

void main() {
  setUpAll(loadAppFonts);

  group('MOB-15: Showdown (contagem) → Payout (resultado)', () {
    testWidgets(
      'durante a contagem (antes de payoutAt): sem resultado, destaque, som, vibração ou stack final; exibe no Payout',
      (tester) async {
        final rig = _Mob15Rig();
        await rig.mount(tester);

        // Entra em Showdown ao vivo: ShowdownRevealed + PotsAwarded (com results) + HandEnded.
        rig.events.add(
          _snapshot(
            phase: TablePhases.betting,
            version: 1,
            seats: _fourSeats(stack0: 580, stack3: 580),
          ),
        );
        await tester.pump();
        rig.sfx.played.clear();
        rig.haptics.fired.clear();

        rig.events.add(
          _env(
            'ShowdownRevealed',
            const ShowdownRevealedPayload(
              limit: 10,
              hands: <ShowdownHandDto>[
                ShowdownHandDto(
                  seat: 0,
                  cards: <PublicCardDto>[
                    PublicCardDto(value: 2, origin: CardOrigin.reveal),
                    PublicCardDto(value: 3, origin: CardOrigin.showdown),
                    PublicCardDto(value: 1, origin: CardOrigin.showdown),
                    PublicCardDto(value: 2, origin: CardOrigin.hit),
                  ],
                  total: 8,
                  busted: false,
                  cardCount: 4,
                  rank: 2,
                ),
                ShowdownHandDto(
                  seat: 3,
                  cards: <PublicCardDto>[
                    PublicCardDto(value: 1, origin: CardOrigin.showdown),
                    PublicCardDto(value: 2, origin: CardOrigin.showdown),
                    PublicCardDto(value: 4, origin: CardOrigin.reveal),
                    PublicCardDto(value: 2, origin: CardOrigin.hit),
                  ],
                  total: 9,
                  busted: false,
                  cardCount: 4,
                  rank: 1,
                ),
              ],
            ),
            version: 2,
          ),
        );
        rig.events.add(
          _env(
            'PotsAwarded',
            PotsAwardedPayload(
              byForfeit: false,
              pots: const <PotAwardDto>[
                PotAwardDto(
                  index: 0,
                  amount: 360,
                  eligibleSeats: <int>[0, 3],
                  winners: <UncalledReturnedDto>[
                    UncalledReturnedDto(seat: 3, amount: 360),
                  ],
                ),
              ],
              stacks: const <StackDto>[
                StackDto(seat: 0, stack: 580),
                StackDto(seat: 1, stack: 540),
                StackDto(seat: 2, stack: 740),
                StackDto(seat: 3, stack: 940),
              ],
              results: _winResults(),
            ),
            version: 3,
          ),
        );
        rig.events.add(
          _env(
            'HandEnded',
            const HandEndedPayload(
              payoutAt: _kNow + 3000,
              nextHandAt: _kNow + 6000,
            ),
            version: 4,
          ),
        );
        await tester.pump(const Duration(milliseconds: 200));

        // Durante a contagem: barra de tempo visível, texto "Revelação", stack ainda é stackBeforePayout (580).
        expect(find.byKey(kEndingBarKey), findsOneWidget);
        expect(find.text('Revelação'), findsOneWidget);
        expect(find.byKey(HandBannerKeys.outcome), findsNothing);
        expect(find.byKey(prizeTagKey(3)), findsNothing);
        expect(find.byKey(prizeTagKey(0)), findsNothing);
        final handStack = tester.widget<PopDigits>(
          find.byKey(const Key('hand-stack')),
        );
        expect(handStack.value, 580);
        // Som de revelação tocou; NENHUM som de vitória, vibração ou fichas voando!
        expect(rig.sfx.sounds, contains(Sfx.reveal));
        expect(rig.sfx.sounds, isNot(contains(Sfx.win)));
        expect(rig.sfx.sounds, isNot(contains(Sfx.chipsCollect)));
        expect(rig.haptics.fired, isEmpty);
        final overlay = tester.state<FxOverlayState>(find.byType(FxOverlay));
        expect(overlay.flyingChips, 0);
        expect(overlay.sparks, 0);

        // Relógio do servidor chega em payoutAt (+3000 ms).
        rig.nowMs = _kNow + 3000;
        await tester.pump(const Duration(milliseconds: 300));
        await tester.pump(const Duration(milliseconds: 350));

        // Agora em Payout: banner de Vitória verde, +240, stack final 940, destaque e sfx_win!
        expect(find.byKey(HandBannerKeys.outcome), findsOneWidget);
        expect(find.text('VITÓRIA'), findsOneWidget);
        expect(
          tester.widget<PixelDigits>(find.byKey(HandBannerKeys.outcomeNet)).text,
          '+240',
        );
        expect(find.byKey(prizeTagKey(3)), findsOneWidget);
        final finalStack = tester.widget<PopDigits>(
          find.byKey(const Key('hand-stack')),
        );
        expect(finalStack.value, 940);
        expect(rig.sfx.sounds, contains(Sfx.win));
        expect(rig.haptics.fired, contains(HapticKind.heavy));

        // O banner compacto (~70%) não cobre o limite nem as cartas do jogador.
        final banner = tester.getRect(find.byKey(HandBannerKeys.outcome));
        final limit = tester.getRect(find.byKey(const Key('limit-plate')));
        final hand = tester.getRect(find.byKey(TableKeys.hand));
        expect(banner.overlaps(limit), isFalse);
        expect(banner.overlaps(hand), isFalse);

        await rig.close(tester);
      },
    );

    testWidgets(
      'empate com lucro (+60): exibe EMPATE azul e +60, sem sfx_win nem vibração de vitória',
      (tester) async {
        final rig = _Mob15Rig();
        await rig.mount(tester);
        rig.events.add(
          _snapshot(
            phase: TablePhases.showdown,
            version: 1,
            seats: _fourSeats(stack0: 760, stack3: 760, showdownOpen: true),
            ending: const HandEndingDto(
              payoutAt: _kNow + 1000,
              nextHandAt: _kNow + 4000,
            ),
            results: _splitProfitResults(),
          ),
        );
        await tester.pump();
        rig.sfx.played.clear();
        rig.haptics.fired.clear();

        // Cruza payoutAt ao vivo.
        rig.nowMs = _kNow + 1000;
        await tester.pump(const Duration(milliseconds: 300));
        await tester.pump(const Duration(milliseconds: 350));

        expect(find.byKey(HandBannerKeys.outcome), findsOneWidget);
        expect(find.text('EMPATE'), findsOneWidget);
        expect(
          tester.widget<PixelDigits>(find.byKey(HandBannerKeys.outcomeNet)).text,
          '+60',
        );
        expect(rig.sfx.sounds, contains(Sfx.chipsCollect));
        expect(rig.sfx.sounds, isNot(contains(Sfx.win)));
        expect(rig.haptics.fired, isNot(contains(HapticKind.heavy)));
        await rig.close(tester);
      },
    );

    testWidgets(
      'W.O. (byForfeit): vai direto ao Payout sem esperar contagem nem abrir cartas',
      (tester) async {
        final rig = _Mob15Rig();
        await rig.mount(tester);
        rig.events.add(
          _snapshot(
            phase: TablePhases.betting,
            version: 1,
            seats: _fourSeats(stack0: 580, stack3: 580, forfeit: true),
          ),
        );
        await tester.pump();
        rig.sfx.played.clear();

        rig.events.add(
          _env(
            'PotsAwarded',
            const PotsAwardedPayload(
              byForfeit: true,
              pots: <PotAwardDto>[
                PotAwardDto(
                  index: 0,
                  amount: 160,
                  eligibleSeats: <int>[3],
                  winners: <UncalledReturnedDto>[
                    UncalledReturnedDto(seat: 3, amount: 160),
                  ],
                ),
              ],
              stacks: <StackDto>[
                StackDto(seat: 0, stack: 580),
                StackDto(seat: 1, stack: 540),
                StackDto(seat: 2, stack: 740),
                StackDto(seat: 3, stack: 740),
              ],
              results: <HandResultDto>[
                HandResultDto(
                  seat: 0,
                  contributed: 40,
                  received: 0,
                  net: -40,
                  stackBeforePayout: 580,
                  outcome: 'Fold',
                ),
                HandResultDto(
                  seat: 3,
                  contributed: 40,
                  received: 160,
                  net: 120,
                  stackBeforePayout: 580,
                  outcome: 'Win',
                ),
              ],
            ),
            version: 2,
          ),
        );
        rig.events.add(
          _env(
            'HandEnded',
            const HandEndedPayload(
              payoutAt: _kNow,
              nextHandAt: _kNow + 3000,
            ),
            version: 3,
          ),
        );
        await tester.pump(const Duration(milliseconds: 350));

        expect(find.byKey(HandBannerKeys.outcome), findsOneWidget);
        expect(find.text('VITÓRIA'), findsOneWidget);
        expect(find.text('Os demais desistiram'), findsOneWidget);
        expect(
          tester.widget<PixelDigits>(find.byKey(HandBannerKeys.outcomeNet)).text,
          '+120',
        );
        expect(rig.sfx.sounds, contains(Sfx.win));
        expect(rig.sfx.sounds, isNot(contains(Sfx.reveal)));
        await rig.close(tester);
      },
    );

    testWidgets(
      'reconexão em Payout restaura o visual sem repetir som, vibração ou voos',
      (tester) async {
        final rig = _Mob15Rig();
        await rig.mount(tester);

        rig.events.add(
          _snapshot(
            phase: TablePhases.payout,
            version: 20,
            seats: _fourSeats(stack0: 580, stack3: 940, showdownOpen: true),
            ending: const HandEndingDto(
              payoutAt: _kNow - 1000,
              nextHandAt: _kNow + 2000,
            ),
            results: _winResults(),
          ),
        );
        await tester.pump(const Duration(milliseconds: 400));

        expect(find.byKey(HandBannerKeys.outcome), findsOneWidget);
        expect(find.text('VITÓRIA'), findsOneWidget);
        expect(find.byKey(prizeTagKey(3)), findsOneWidget);
        expect(rig.sfx.played, isEmpty);
        expect(rig.haptics.fired, isEmpty);
        final overlay = tester.state<FxOverlayState>(find.byType(FxOverlay));
        expect(overlay.flyingChips, 0);
        expect(overlay.sparks, 0);
        await rig.close(tester);
      },
    );

    testWidgets(
      'modo silencioso e Reduzir movimento: sem som; sem voos nem partículas no pagamento',
      (tester) async {
        final rig = _Mob15Rig();
        await rig.mount(tester, sound: false, reduceMotion: true);
        rig.events.add(
          _snapshot(
            phase: TablePhases.showdown,
            version: 1,
            seats: _fourSeats(stack0: 580, stack3: 940, showdownOpen: true),
            ending: const HandEndingDto(
              payoutAt: _kNow + 500,
              nextHandAt: _kNow + 3500,
            ),
            results: _winResults(),
          ),
        );
        await tester.pump();
        rig.nowMs = _kNow + 500;
        await tester.pump(const Duration(milliseconds: 300));
        await tester.pump(const Duration(milliseconds: 100));

        expect(find.byKey(HandBannerKeys.outcome), findsOneWidget);
        expect(find.text('VITÓRIA'), findsOneWidget);
        expect(rig.sfx.played, isEmpty);
        final overlay = tester.state<FxOverlayState>(find.byType(FxOverlay));
        expect(overlay.flyingChips, 0);
        expect(overlay.sparks, 0);
        await rig.close(tester);
      },
    );
  });

  group('MOB-15: saída protegida (SetLeaveAfterHand / LeaveSettledHand)', () {
    testWidgets(
      'na mão: Sair ao fim envia SetLeaveAfterHand; Cancelar saída só após ack; não repete em voo; snapshot vence ack atrasado',
      (tester) async {
        final rig = _Mob15Rig();
        await rig.mount(tester);
        rig.events.add(
          _snapshot(
            phase: TablePhases.betting,
            version: 1,
            leaveAfterHand: false,
          ),
        );
        await tester.pump();

        // Alvo discreto ≥ 48 dp com texto "Sair ao fim".
        expect(find.text('Sair ao fim'), findsOneWidget);
        final size = tester.getSize(find.byKey(kTableBackKey));
        expect(size.width, greaterThanOrEqualTo(48));
        expect(size.height, greaterThanOrEqualTo(48));

        // Segura o ack: segundo toque não repete o comando e rótulo ainda não muda.
        final hold = Completer<void>();
        rig.commands.hold = hold;
        await tester.tap(find.byKey(kTableBackKey));
        await tester.pump();
        await tester.tap(find.byKey(kTableBackKey));
        await tester.pump();
        expect(rig.commands.sent, hasLength(1));
        expect(rig.commands.sent.single.name, 'setLeaveAfterHand');
        expect(rig.commands.sent.single.args['enabled'], isTrue);
        expect(find.text('Sair ao fim'), findsOneWidget);
        expect(find.text('Cancelar saída'), findsNothing);

        // Ack ok: agora muda para "Cancelar saída".
        hold.complete();
        rig.commands.hold = null;
        await tester.pump();
        await tester.pump();
        expect(find.text('Cancelar saída'), findsOneWidget);

        // Snapshot prevalece sobre ack atrasado: dispara cancelar, snapshot chega com true,
        // depois ack ok do cancelar chega atrasado → snapshot (true) vence!
        final hold2 = Completer<void>();
        rig.commands.hold = hold2;
        await tester.tap(find.byKey(kTableBackKey));
        await tester.pump();
        expect(rig.commands.sent, hasLength(2));
        expect(rig.commands.sent.last.args['enabled'], isFalse);

        // Reconexão/snapshot com leaveAfterHand: true antes do ack atrasado.
        rig.events.add(
          _snapshot(
            phase: TablePhases.betting,
            version: 2,
            leaveAfterHand: true,
          ),
        );
        await tester.pump();
        hold2.complete();
        rig.commands.hold = null;
        await tester.pump();
        expect(find.text('Cancelar saída'), findsOneWidget);
        expect(rig.legacyLeaves, 0);
        await rig.close(tester);
      },
    );

    testWidgets(
      'erro em SetLeaveAfterHand não muda estado e NUNCA chama LeaveTable',
      (tester) async {
        final rig = _Mob15Rig();
        await rig.mount(tester);
        rig.events.add(
          _snapshot(
            phase: TablePhases.betting,
            version: 1,
            leaveAfterHand: false,
          ),
        );
        await tester.pump();

        rig.commands.nextAck = (id) =>
            rig.commands.failure(id, ErrorCodes.staleTurn);
        await tester.tap(find.byKey(kTableBackKey));
        await tester.pump();
        expect(find.text('Sair ao fim'), findsOneWidget);
        expect(rig.legacyLeaves, 0);
        await rig.close(tester);
      },
    );

    testWidgets(
      'no intervalo (Payout/Showdown): Sair em um toque envia LeaveSettledHand com aquele handId',
      (tester) async {
        final rig = _Mob15Rig();
        await rig.mount(tester);
        rig.events.add(
          _snapshot(
            phase: TablePhases.payout,
            version: 5,
            leaveAfterHand: false,
            ending: const HandEndingDto(
              payoutAt: _kNow - 1000,
              nextHandAt: _kNow + 2000,
            ),
            results: _winResults(),
          ),
        );
        await tester.pump();

        expect(find.text('Sair'), findsOneWidget);
        await tester.tap(find.byKey(kTableBackKey));
        await tester.pump();
        expect(rig.settledLeaves, <String>[_kHandId]);
        expect(rig.legacyLeaves, 0);
        expect(find.byKey(LeaveConfirmKeys.panel), findsNothing);
        await rig.close(tester);
      },
    );

    testWidgets(
      'servidor antigo (leaveAfterHand ausente): preserva saída legada com confirmação',
      (tester) async {
        final rig = _Mob15Rig();
        await rig.mount(tester);
        rig.events.add(
          _snapshot(
            phase: TablePhases.betting,
            version: 1,
            leaveAfterHand: null,
          ),
        );
        await tester.pump();

        expect(find.text('Sair ao fim'), findsNothing);
        await tester.tap(find.byKey(kTableBackKey));
        await tester.pump();
        expect(find.byKey(LeaveConfirmKeys.panel), findsOneWidget);
        await rig.close(tester);
      },
    );

    test('LobbyController.leaveSettledHand: erro NUNCA vira LeaveTable', () async {
      final transport = FakeTransport();
      final hub = HubClient(
        transport: transport,
        clock: ServerClock(localNow: () => _kNow),
        clockSamplesOnConnect: 0,
      );
      await hub.start();
      final ctl = LobbyController(hub: hub, newId: () => 'cmd-1');

      transport.push(
        _snapshot(phase: TablePhases.payout, version: 1).toJson(),
      );
      expect(ctl.phase, LobbyPhase.seated);

      // STALE_TURN: continua sentado com erro, nunca envia LeaveTable.
      transport.autoReply['LeaveSettledHand'] = (arg) {
        expect(arg['handId'], _kHandId);
        return const CommandAck(
          ok: false,
          commandId: 'cmd-1',
          error: ErrorDto(code: ErrorCodes.staleTurn, message: 'stale'),
        ).toJson();
      };
      await ctl.leaveSettledHand(_kHandId);
      expect(ctl.phase, LobbyPhase.seated);
      expect(ctl.error, isNotNull);
      expect(transport.calls('LeaveTable'), isEmpty);

      ctl.dispose();
      await hub.dispose();
    });

    testWidgets(
      'SEC-D305-01: jogador local waiting em InHand não mostra Sair ao fim e usa saída normal',
      (tester) async {
        final rig = _Mob15Rig();
        await rig.mount(tester);
        final seats = List<SeatDto>.of(_fourSeats())
          ..[3] = const SeatDto(
            seat: 3,
            status: SeatStatus.waiting,
            playerId: 'p3',
            displayName: 'Você',
            stack: 600,
            roundContrib: 0,
            handContrib: 0,
            isYou: true,
            cards: <CardDto>[],
          );
        rig.events.add(
          _snapshot(
            phase: TablePhases.betting,
            version: 1,
            seats: seats,
            leaveAfterHand: false,
          ),
        );
        await tester.pump();

        expect(find.text('Sair ao fim'), findsNothing);
        expect(find.text('Cancelar saída'), findsNothing);
        await tester.tap(find.byKey(kTableBackKey));
        await tester.pump();
        expect(rig.commands.sent, isEmpty);
        expect(find.byKey(LeaveConfirmKeys.panel), findsOneWidget);
        await tester.tap(find.byKey(LeaveConfirmKeys.leave));
        await tester.pump();
        expect(rig.legacyLeaves, 1);
        expect(rig.settledLeaves, isEmpty);
        await rig.close(tester);
      },
    );

    testWidgets(
      'SEC-D305-01: jogador local recém-sentado (waiting / ausente de results) em Showdown/Payout usa saída normal',
      (tester) async {
        final rig = _Mob15Rig();
        await rig.mount(tester);
        final waitingSeats = List<SeatDto>.of(_fourSeats(showdownOpen: true))
          ..[3] = const SeatDto(
            seat: 3,
            status: SeatStatus.waiting,
            playerId: 'p3',
            displayName: 'Você',
            stack: 600,
            roundContrib: 0,
            handContrib: 0,
            isYou: true,
            cards: <CardDto>[],
          );
        // Payout com `results` sem o assento 3 (jogador sentou no intervalo).
        final resultsWithoutYou = _winResults()
            .where((r) => r.seat != 3)
            .toList();
        rig.events.add(
          _snapshot(
            phase: TablePhases.payout,
            version: 5,
            seats: waitingSeats,
            leaveAfterHand: false,
            ending: const HandEndingDto(
              payoutAt: _kNow - 1000,
              nextHandAt: _kNow + 2000,
            ),
            results: resultsWithoutYou,
          ),
        );
        await tester.pump();

        expect(find.text('Sair'), findsNothing);
        await tester.tap(find.byKey(kTableBackKey));
        await tester.pump();
        expect(rig.settledLeaves, isEmpty);
        expect(find.byKey(LeaveConfirmKeys.panel), findsOneWidget);
        await tester.tap(find.byKey(LeaveConfirmKeys.leave));
        await tester.pump();
        expect(rig.legacyLeaves, 1);

        // Também em Showdown sem `results` (servidor legado) com status `waiting`:
        rig.events.add(
          _snapshot(
            phase: TablePhases.showdown,
            version: 6,
            seats: waitingSeats,
            leaveAfterHand: false,
            results: null,
          ),
        );
        await tester.pump();

        expect(find.text('Sair'), findsNothing);
        await tester.tap(find.byKey(kTableBackKey));
        await tester.pump();
        expect(rig.settledLeaves, isEmpty);
        expect(find.byKey(LeaveConfirmKeys.panel), findsOneWidget);
        await rig.close(tester);
      },
    );

    test(
      'SEC-D305-01: LobbyController.leaveSettledHand com NOT_SEATED mantém seated, nunca chama LeaveTable e pede Resync',
      () async {
        final transport = FakeTransport();
        final hub = HubClient(
          transport: transport,
          clock: ServerClock(localNow: () => _kNow),
          clockSamplesOnConnect: 0,
        );
        await hub.start();
        final ctl = LobbyController(hub: hub, newId: () => 'cmd-ns');

        final snap = _snapshot(phase: TablePhases.payout, version: 1).toJson();
        transport.push(snap);
        expect(ctl.phase, LobbyPhase.seated);

        // LeaveSettledHand devolve NOT_SEATED (ex.: jogador está seated como waiting, fora da mão).
        transport.autoReply['LeaveSettledHand'] = (_) => const CommandAck(
          ok: false,
          commandId: 'cmd-ns',
          error: ErrorDto(code: ErrorCodes.notSeated, message: 'not in hand'),
        ).toJson();
        // Resync confirma que o jogador ainda está sentado na mesa.
        transport.autoReply['Resync'] = (_) => resyncAckFrame(
          _snapshot(phase: TablePhases.payout, version: 2).toJson(),
        );

        await ctl.leaveSettledHand(_kHandId);
        // Ainda sentado, nunca enviou LeaveTable e disparou Resync.
        expect(ctl.phase, LobbyPhase.seated);
        expect(ctl.tableId, _kTableId);
        expect(transport.calls('LeaveTable'), isEmpty);
        expect(transport.calls('Resync'), hasLength(1));

        // Deixa o microtask do Resync concluir: snapshot confirma seated.
        await Future<void>.delayed(Duration.zero);
        expect(ctl.phase, LobbyPhase.seated);
        expect(ctl.tableId, _kTableId);
        expect(transport.calls('LeaveTable'), isEmpty);

        // Só se o próprio Resync responder NOT_SEATED o servidor confirma saída da mesa.
        transport.autoReply['Resync'] = (_) => <String, dynamic>{
          'ok': false,
          'commandId': 'r2',
          'payload': null,
          'error': <String, dynamic>{
            'code': ErrorCodes.notSeated,
            'message': 'not seated',
          },
        };
        await ctl.leaveSettledHand(_kHandId);
        expect(ctl.phase, LobbyPhase.seated); // ainda não saiu antes do Resync
        await Future<void>.delayed(Duration.zero);
        expect(ctl.phase, LobbyPhase.idle);
        expect(transport.calls('LeaveTable'), isEmpty);

        ctl.dispose();
        await hub.dispose();
      },
    );

    test(
      'SEC-D305-02: servidor legado enviando PotsAwarded(byForfeit: false, results: null) antes de HandEnded mantém isCountingShowdown true e beatFor não dispara fichas/som',
      () {
        final initial = reduceTable(
          null,
          _snapshot(phase: TablePhases.showdown, version: 1, results: null),
        )!;
        final afterAward = reduceTable(
          initial,
          _env(
            'PotsAwarded',
            const PotsAwardedPayload(
              byForfeit: false,
              pots: <PotAwardDto>[
                PotAwardDto(
                  index: 0,
                  amount: 360,
                  eligibleSeats: <int>[0, 3],
                  winners: <UncalledReturnedDto>[
                    UncalledReturnedDto(seat: 3, amount: 360),
                  ],
                ),
              ],
              stacks: <StackDto>[
                StackDto(seat: 0, stack: 580),
                StackDto(seat: 1, stack: 540),
                StackDto(seat: 2, stack: 740),
                StackDto(seat: 3, stack: 940),
              ],
              results: null,
            ),
            version: 2,
          ),
        )!;

        expect(afterAward.view.phase, TablePhases.showdown);
        expect(afterAward.view.ending, isNull);
        expect(afterAward.view.results, isNull);
        expect(isCountingShowdown(afterAward), isTrue);

        final beat = beatFor(initial, afterAward);
        expect(beat, isNull);
      },
    );
  });

  group('MOB-15: anúncio de fase e rodada de apostas', () {
    testWidgets(
      'CardsRevealed mostra Apostas 1 sobre dourado sem interceptar toques',
      (tester) async {
        final rig = _Mob15Rig();
        await rig.mount(tester);
        rig.events.add(
          _snapshot(
            phase: TablePhases.dealing,
            version: 1,
            seats: _fourSeats(),
          ),
        );
        await tester.pump();
        rig.events.add(
          _env(
            'CardsRevealed',
            const CardsRevealedPayload(
              reveals: <RevealDto>[
                RevealDto(seat: 0, value: 2, auto: false),
                RevealDto(seat: 3, value: 4, slot: 2, auto: false),
              ],
            ),
            version: 2,
          ),
        );
        await tester.pump();

        expect(find.byKey(HandBannerKeys.phaseBanner), findsOneWidget);
        expect(find.byKey(HandBannerKeys.bettingRoundBadge), findsOneWidget);
        expect(find.text('Apostas'), findsOneWidget);
        // Está dentro de IgnorePointer (nunca intercepta toques).
        expect(
          find.ancestor(
            of: find.byKey(HandBannerKeys.phaseBanner),
            matching: find.byType(IgnorePointer),
          ),
          findsWidgets,
        );

        // Some depois do tempo do anúncio.
        await tester.pump(kPhaseAnnouncementDuration + const Duration(milliseconds: 50));
        expect(find.byKey(HandBannerKeys.phaseBanner), findsNothing);
        await rig.close(tester);
      },
    );
  });
}
