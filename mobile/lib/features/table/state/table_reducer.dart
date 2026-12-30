/// Aplica um evento da mesa sobre o [TableState] (docs/03 §3.6). Função pura.
///
/// Regra de ouro 1 (`AGENTS.md` §4): o cliente não decide nada de jogo. Cada campo do snapshot vem
/// de um valor que o evento traz (`stack`, `roundContrib`, `currentBet`, `pots`, cartas, `turn`…) ou
/// da regra de projeção do snapshot (docs/03 §3.5/§3.6 e `SeatProjection` do servidor): qual carta
/// aparece para quem, o `status` pela ordem `folded > allIn > stayed > active`, e o que zera entre
/// mãos. `stack`, `handContrib` e `status` em `AntesPosted`, `BetPlaced` e `BettingRoundEnded` são os
/// valores finais do servidor (docs/03 §3.6, regra 7): o app copia. Os ajustes por diferença
/// (`amount`, `chipsAdded`, `uncalledReturned`) só valem contra um servidor antigo, que não manda
/// esses campos. Nenhum vencedor, pote, total de mão ou legalidade é calculado aqui.
///
/// A ordem (`v == last+1`, gap → `Resync`) é do `EventSequencer`; este reducer só aplica.
library;

import '../../../contracts/contracts.dart';
import 'table_state.dart';

/// Cartas iniciais por jogador (docs/01 §3, docs/03 §2.2 `DealingCards`). `CardsDealt` só manda as
/// cartas ao dono; os outros veem esta quantidade de cartas fechadas.
const int kInitialCards = 3;

/// Nome das fases no snapshot (docs/03 §2 e `PhaseOf` do servidor).
abstract final class TablePhases {
  static const String waitingForPlayers = 'WaitingForPlayers';
  static const String dealing = 'Dealing';
  static const String betting = 'Betting';
  static const String hitOrStay = 'HitOrStay';
  static const String showdown = 'Showdown';
  static const String payout = 'Payout';

  /// `step` de `Dealing` com a janela de revelação aberta.
  static const String choosingReveal = 'ChoosingReveal';
}

/// Aplica [e] sobre [s]. `TableSnapshot` substitui o estado inteiro; sem estado (ou de outra mesa),
/// só um snapshot cria estado e os demais eventos são ignorados.
TableState? reduceTable(TableState? s, EventEnvelope e) {
  final p = e.payload;
  if (p is TableSnapshotPayload) {
    final keepOffer =
        s != null &&
            s.tableId == e.tableId &&
            p.seats.elementAtOrNull(p.yourSeat)?.status == SeatStatus.sittingOut
        ? s.rebuyOffer
        : null;
    return TableState.fromSnapshot(e, keepRebuyOffer: keepOffer);
  }
  if (s == null || e.tableId != s.tableId || e.stateVersion == 0) return s;

  var st = s;
  // Só para servidor antigo, sem `SeatChanged.handCleared`: a mão mudou sem `HandStarted` (cleanup:
  // o envelope passa a vir sem `handId`), então o snapshot do servidor deixa de ter mão.
  if (e.handId != st.handId && st.handId != null) st = _endHand(st);
  st = st.copyWith(
    handId: e.handId,
    stateVersion: e.stateVersion,
    serverTime: e.serverTime,
    lastEvent: e,
  );
  return _apply(st, p);
}

TableState _apply(TableState s, ServerEventPayload p) => switch (p) {
  // Fim da mão explícito (docs/03 §3.6, regra 6): limpa a mesa e depois aplica o assento.
  SeatChangedPayload() => _seatChanged(
    p.handCleared == true ? _endHand(s) : s,
    p.seat,
  ),
  HandStartedPayload() => _handStarted(s, p),
  AntesPostedPayload() => _antesPosted(s, p),
  LimitRolledPayload() => s.copyWith(view: s.view.copyWith(limit: p.limit)),
  CardsDealtPayload() => _cardsDealt(s, p),
  RevealPhaseStartedPayload() => _revealStarted(s, p),
  PlayerReadyPayload() => _playerReady(s, p),
  CardsRevealedPayload() => _cardsRevealed(s, p),
  TurnStartedPayload() => s.copyWith(
    view: s.view.copyWith(
      phase: p.phase,
      step: null,
      turn: TurnDto(
        turnId: p.turnId,
        seat: p.seat,
        phase: p.phase,
        bettingRound: p.bettingRound,
        deadline: p.deadline,
        legal: p.legal,
      ),
    ),
    bettingRound: p.bettingRound ??
        (p.phase == TablePhases.betting ? s.bettingRound : null),
  ),
  BetPlacedPayload() => _betPlaced(s, p),
  BettingRoundEndedPayload() => _bettingRoundEnded(s, p),
  PlayerHitPayload() => _playerHit(s, p),
  PlayerStayedPayload() => _playerStayed(s, p),
  HitPhaseEndedPayload() => _hitPhaseEnded(s),
  ShowdownRevealedPayload() => _showdown(s, p),
  PotsAwardedPayload() => _potsAwarded(s, p),
  HandEndedPayload() => _handEnded(s, p),
  AfkStrikePayload() => _updateSeat(
    s,
    p.seat,
    (seat) => seat.copyWith(afkStrikes: p.strikes),
  ),
  PlayerRemovedPayload() => p.seat == s.yourSeat ? s.copyWith(removal: p) : s,
  RebuyOfferPayload() => s.copyWith(rebuyOffer: p),
  // Eventos de conexão não mudam a mesa; tipo desconhecido: só a versão anda.
  TableSnapshotPayload() ||
  ServerNoticePayload() ||
  SessionReplacedPayload() ||
  ClientOutdatedPayload() ||
  UnknownEventPayload() => s,
};

// ---------------------------------------------------------------- assentos

TableState _updateSeat(
  TableState s,
  int index,
  SeatDto Function(SeatDto seat) f,
) {
  final seat = s.seat(index);
  if (seat == null || seat.status == SeatStatus.empty) return s;
  final seats = List<SeatDto>.of(s.seats);
  seats[index] = f(seat);
  return s.copyWith(view: s.view.copyWith(seats: seats));
}

TableState _updateSeats(TableState s, SeatDto Function(SeatDto seat) f) =>
    s.copyWith(
      view: s.view.copyWith(
        seats: <SeatDto>[
          for (final seat in s.seats)
            seat.status == SeatStatus.empty ? seat : f(seat),
        ],
      ),
    );

/// Regra de entrega 1 (docs/03 §3.6): o `SeatChanged` traz o assento público (sem `isYou` nem
/// `cards`); o cliente atualiza o resto e mantém as cartas que já conhece.
TableState _seatChanged(TableState s, SeatDto pub) {
  final index = pub.seat;
  final old = s.seat(index);
  if (old == null) return s;
  final SeatDto next;
  if (pub.status == SeatStatus.empty) {
    next = SeatDto(seat: index, status: SeatStatus.empty);
  } else {
    final samePlayer =
        old.status != SeatStatus.empty && old.playerId == pub.playerId;
    next = SeatDto(
      seat: index,
      status: pub.status,
      playerId: pub.playerId,
      displayName: pub.displayName,
      avatarSku: pub.avatarSku,
      cardBackSku: pub.cardBackSku,
      stack: pub.stack,
      roundContrib: pub.roundContrib,
      handContrib: pub.handContrib,
      afkStrikes: pub.afkStrikes,
      isYou: index == s.yourSeat,
      cards: samePlayer ? (old.cards ?? const <CardDto>[]) : const <CardDto>[],
    );
  }
  final seats = List<SeatDto>.of(s.seats)..[index] = next;
  var view = s.view.copyWith(seats: seats);
  var st = s;
  if (index == s.yourSeat) {
    // Saiu da mão na janela de revelação: não há mais o que escolher (docs/03 §3.6 `yourChoice`).
    final reveal = view.reveal;
    if (reveal != null && next.status == SeatStatus.folded) {
      view = view.copyWith(
        reveal: RevealWindowDto(
          deadline: reveal.deadline,
          readySeats: reveal.readySeats,
          yourChoice: null,
        ),
      );
    }
    // Recomprou (ou saiu): a oferta acabou.
    if (next.status != SeatStatus.sittingOut) {
      st = st.copyWith(rebuyOffer: null);
    }
  }
  return st.copyWith(view: view);
}

/// Status na mão, pela ordem da projeção do servidor: `folded > allIn > stayed > active`.
/// `allIn` = stack zerado na mão (o próprio motor marca assim).
SeatStatus _handStatus(SeatDto seat, int stack, bool stayed) {
  if (seat.status == SeatStatus.folded) return SeatStatus.folded;
  if (stack == 0) return SeatStatus.allIn;
  return stayed ? SeatStatus.stayed : SeatStatus.active;
}

// ---------------------------------------------------------------- mão

/// Fim da mão (cleanup): o snapshot sem mão tem fase `WaitingForPlayers`, sem cartas, potes, limite
/// nem contribuições, e os status da mão voltam a `active` (`SeatProjection.Status`).
TableState _endHand(TableState s) {
  final ended = _updateSeats(
    s,
    (seat) => seat.copyWith(
      status: switch (seat.status) {
        SeatStatus.folded ||
        SeatStatus.allIn ||
        SeatStatus.stayed => SeatStatus.active,
        _ => seat.status,
      },
      roundContrib: 0,
      handContrib: 0,
      cards: const <CardDto>[],
    ),
  );
  return ended.copyWith(
    view: ended.view.copyWith(
      phase: TablePhases.waitingForPlayers,
      step: null,
      handNumber: null,
      limit: null,
      deckCount: 0,
      pots: const <PotDto>[],
      turn: null,
      reveal: null,
      currentBet: 0,
      ending: null,
      results: null,
      leaveAfterHand: ended.view.leaveAfterHand == null ? null : false,
    ),
    participants: const <int>[],
    stayedSeats: const <int>{},
    bettingRound: null,
    potTotal: null,
    showdown: null,
    awards: null,
    nextHandAt: null,
  );
}

TableState _handStarted(TableState s, HandStartedPayload p) {
  final participants = p.participants.toSet();
  final st = _updateSeats(
    s,
    (seat) => seat.copyWith(
      status: participants.contains(seat.seat) ? SeatStatus.active : null,
      roundContrib: 0,
      handContrib: 0,
      cards: const <CardDto>[],
    ),
  );
  return st.copyWith(
    view: st.view.copyWith(
      phase: TablePhases.dealing,
      step: null,
      ante: p.ante,
      buttonSeat: p.buttonSeat,
      handNumber: p.handNumber,
      limit: null,
      deckCount: p.deckCount,
      pots: const <PotDto>[],
      turn: null,
      reveal: null,
      currentBet: 0,
      ending: null,
      results: null,
      leaveAfterHand: st.view.leaveAfterHand == null ? null : false,
    ),
    participants: List<int>.unmodifiable(p.participants),
    stayedSeats: const <int>{},
    bettingRound: null,
    potTotal: null,
    showdown: null,
    awards: null,
    nextHandAt: null,
    rebuyOffer: null,
    removal: null,
  );
}

TableState _antesPosted(TableState s, AntesPostedPayload p) {
  var st = s;
  for (final a in p.posted) {
    st = _updateSeat(
      st,
      a.seat,
      (seat) => seat.copyWith(
        stack: a.stack ?? (seat.stack ?? 0) - a.amount,
        handContrib: a.handContrib ?? (seat.handContrib ?? 0) + a.amount,
        status: a.status ?? (a.allIn ? SeatStatus.allIn : null),
      ),
    );
  }
  return st.copyWith(view: st.view.copyWith(pots: p.pots));
}

TableState _cardsDealt(TableState s, CardsDealtPayload p) {
  final own = p.yourCards;
  final hiddenCount = own?.length ?? kInitialCards;
  var st = s;
  for (final index in s.participants) {
    st = _updateSeat(
      st,
      index,
      (seat) => seat.copyWith(
        cards: index == s.yourSeat && own != null
            ? List<CardDto>.unmodifiable(own)
            : List<CardDto>.filled(hiddenCount, const HiddenCardDto()),
      ),
    );
  }
  return st.copyWith(view: st.view.copyWith(deckCount: p.deckCount));
}

TableState _revealStarted(TableState s, RevealPhaseStartedPayload p) {
  final you = s.you;
  final inHand =
      s.participants.contains(s.yourSeat) &&
      you != null &&
      you.status != SeatStatus.folded;
  return s.copyWith(
    view: s.view.copyWith(
      phase: TablePhases.dealing,
      step: TablePhases.choosingReveal,
      reveal: RevealWindowDto(
        deadline: p.deadline,
        readySeats: const <int>[],
        yourChoice: inHand ? const RevealChoiceDto(slot: null) : null,
      ),
    ),
  );
}

TableState _playerReady(TableState s, PlayerReadyPayload p) {
  final reveal = s.view.reveal;
  if (reveal == null || reveal.readySeats.contains(p.seat)) return s;
  final ready = <int>[...reveal.readySeats, p.seat]..sort();
  return s.copyWith(
    view: s.view.copyWith(
      reveal: RevealWindowDto(
        deadline: reveal.deadline,
        readySeats: List<int>.unmodifiable(ready),
        yourChoice: reveal.yourChoice,
      ),
    ),
  );
}

/// Revelação (docs/03 §3.5 e `SeatViewProjector`): o dono vê a carta aberta no próprio slot; os
/// outros veem as fechadas e depois a revelada, sem slot (a posição não diz qual foi escolhida).
TableState _cardsRevealed(TableState s, CardsRevealedPayload p) {
  var st = s;
  for (final r in p.reveals) {
    st = _updateSeat(st, r.seat, (seat) {
      final cards = seat.cards ?? const <CardDto>[];
      final slot = r.slot;
      if (r.seat == s.yourSeat && slot != null) {
        return seat.copyWith(
          cards: List<CardDto>.unmodifiable(<CardDto>[
            for (final c in cards)
              if (c is OwnCardDto && c.slot == slot)
                OwnCardDto(
                  value: r.value,
                  slot: slot,
                  origin: CardOrigin.reveal,
                  faceUp: true,
                )
              else
                c,
          ]),
        );
      }
      final closed = cards.whereType<HiddenCardDto>().length;
      return seat.copyWith(
        cards: List<CardDto>.unmodifiable(<CardDto>[
          for (var i = 0; i < closed - 1; i++) const HiddenCardDto(),
          PublicCardDto(value: r.value, origin: CardOrigin.reveal),
          ...cards.where((c) => c is! HiddenCardDto),
        ]),
      );
    });
  }
  // A janela fechou: começa a 1ª rodada de apostas (docs/03 §2.2).
  return st.copyWith(
    view: st.view.copyWith(
      phase: TablePhases.betting,
      step: null,
      reveal: null,
    ),
    bettingRound: 1,
  );
}

TableState _betPlaced(TableState s, BetPlacedPayload p) {
  final st = _updateSeat(
    s,
    p.seat,
    (seat) => seat.copyWith(
      stack: p.stack,
      roundContrib: p.roundContrib,
      handContrib: p.handContrib ?? (seat.handContrib ?? 0) + p.chipsAdded,
      status:
          p.status ??
          (p.action == BetAction.fold
              ? SeatStatus.folded
              : _handStatus(seat, p.stack, s.stayedSeats.contains(p.seat))),
    ),
  );
  return st.copyWith(
    view: st.view.copyWith(currentBet: p.currentBet, turn: null),
    potTotal: p.potTotal,
  );
}

TableState _bettingRoundEnded(TableState s, BettingRoundEndedPayload p) {
  var st = s;
  final seats = p.seats;
  if (seats != null) {
    // Já com a aposta não paga devolvida: `uncalledReturned` fica só para a animação.
    for (final c in seats) {
      st = _updateSeat(
        st,
        c.seat,
        (seat) => seat.copyWith(
          stack: c.stack,
          handContrib: c.handContrib,
          status: c.status,
        ),
      );
    }
  } else {
    for (final u in p.uncalledReturned) {
      st = _updateSeat(st, u.seat, (seat) {
        final stack = (seat.stack ?? 0) + u.amount;
        return seat.copyWith(
          stack: stack,
          handContrib: (seat.handContrib ?? 0) - u.amount,
          status: _handStatus(seat, stack, s.stayedSeats.contains(u.seat)),
        );
      });
    }
  }
  st = _updateSeats(st, (seat) => seat.copyWith(roundContrib: 0));
  return st.copyWith(
    view: st.view.copyWith(
      // Fim da 1ª rodada abre as compras; o fim da 2ª é seguido do showdown ou do W.O.
      phase: p.round == 1 ? TablePhases.hitOrStay : null,
      pots: p.pots,
      currentBet: 0,
      turn: null,
    ),
    bettingRound: null,
    potTotal: null,
  );
}

TableState _playerHit(TableState s, PlayerHitPayload p) {
  final st = _updateSeat(
    s,
    p.seat,
    (seat) => seat.copyWith(
      cards: List<CardDto>.unmodifiable(<CardDto>[...?seat.cards, p.card]),
    ),
  );
  return st.copyWith(
    view: st.view.copyWith(deckCount: p.deckCount, turn: null),
  );
}

TableState _playerStayed(TableState s, PlayerStayedPayload p) {
  final stayed = <int>{...s.stayedSeats, p.seat};
  final st = _updateSeat(
    s,
    p.seat,
    (seat) => seat.copyWith(status: _handStatus(seat, seat.stack ?? 0, true)),
  );
  return st.copyWith(
    view: st.view.copyWith(turn: null),
    stayedSeats: Set<int>.unmodifiable(stayed),
  );
}

/// Fim das compras: quem não parou conta como parado (baralho vazio, docs/01 §5.5 e
/// `HitPhaseEnded` do contrato); começa a 2ª rodada de apostas (docs/03 §2.2).
TableState _hitPhaseEnded(TableState s) {
  final stayed = <int>{...s.stayedSeats};
  var st = s;
  for (final index in s.participants) {
    final seat = st.seat(index);
    if (seat == null || seat.status == SeatStatus.folded) continue;
    stayed.add(index);
    st = _updateSeat(
      st,
      index,
      (seat) => seat.copyWith(status: _handStatus(seat, seat.stack ?? 0, true)),
    );
  }
  return st.copyWith(
    view: st.view.copyWith(phase: TablePhases.betting, turn: null),
    stayedSeats: Set<int>.unmodifiable(stayed),
    bettingRound: 2,
  );
}

/// Showdown: os outros passam a ter as cartas do payload (na ordem dele); o dono mantém a ordem
/// por slot e só vira as fechadas (`SeatViewProjector.OwnCards`).
TableState _showdown(TableState s, ShowdownRevealedPayload p) {
  var st = s;
  for (final h in p.hands) {
    st = _updateSeat(st, h.seat, (seat) {
      if (h.seat != s.yourSeat) {
        return seat.copyWith(cards: List<CardDto>.unmodifiable(h.cards));
      }
      return seat.copyWith(
        cards: List<CardDto>.unmodifiable(<CardDto>[
          for (final c in seat.cards ?? const <CardDto>[])
            if (c is OwnCardDto && !c.faceUp)
              OwnCardDto(
                value: c.value,
                slot: c.slot,
                origin: CardOrigin.showdown,
                faceUp: true,
              )
            else
              c,
        ]),
      );
    });
  }
  return st.copyWith(
    view: st.view.copyWith(
      phase: TablePhases.showdown,
      step: null,
      limit: p.limit,
      turn: null,
      currentBet: 0,
    ),
    bettingRound: null,
    showdown: p,
  );
}

/// Prêmios: os stacks finais vêm do payload; fora da mão em curso o snapshot zera as contribuições.
/// Por W.O. não há showdown e a fase já é `Payout` (docs/03 §3.6, `PhaseOf` do servidor).
TableState _potsAwarded(TableState s, PotsAwardedPayload p) {
  final stacks = <int, int>{for (final x in p.stacks) x.seat: x.stack};
  final st = _updateSeats(
    s,
    (seat) => seat.copyWith(
      stack: stacks[seat.seat],
      roundContrib: 0,
      handContrib: 0,
    ),
  );
  return st.copyWith(
    view: st.view.copyWith(
      phase: p.byForfeit ? TablePhases.payout : null,
      turn: null,
      currentBet: 0,
      results: p.results,
    ),
    bettingRound: null,
    awards: p,
    potTotal: null,
  );
}

/// `HandEnded`: guarda os horários da mão liquidada, com a mesma forma do `ending` do snapshot.
/// Sem `payoutAt` (servidor antigo) não há `ending`, e a fase fica em `Showdown`.
TableState _handEnded(TableState s, HandEndedPayload p) {
  final payoutAt = p.payoutAt;
  return s.copyWith(
    view: s.view.copyWith(
      ending: payoutAt == null
          ? null
          : HandEndingDto(payoutAt: payoutAt, nextHandAt: p.nextHandAt),
    ),
    nextHandAt: p.nextHandAt,
  );
}

/// `Showdown` → `Payout` quando o relógio do servidor chega em `payoutAt` (docs/03 §3.6, regra 8).
/// Quem vê o relógio é o `TableStore`; fora de `Showdown` ou sem `ending`, nada muda.
TableState enterPayout(TableState s) {
  if (s.view.phase != TablePhases.showdown || s.view.ending == null) return s;
  return s.copyWith(view: s.view.copyWith(phase: TablePhases.payout));
}

/// A escolha de carta do próprio jogador (ack `ok` do `ChooseReveal`): o servidor não a anuncia por
/// evento (`PlayerReady` não diz qual), então o cliente registra o que ele mesmo pediu.
TableState recordRevealChoice(TableState s, int slot) {
  final reveal = s.view.reveal;
  if (reveal == null || reveal.yourChoice == null) return s;
  return s.copyWith(
    view: s.view.copyWith(
      reveal: RevealWindowDto(
        deadline: reveal.deadline,
        readySeats: reveal.readySeats,
        yourChoice: RevealChoiceDto(slot: slot),
      ),
    ),
  );
}

/// Confirmação (ack `ok`) do `SetLeaveAfterHand` para a mão [handId] (D-305).
/// Não aplica se a mão mudou ou se o servidor não expõe `leaveAfterHand`.
TableState recordLeaveAfterHand(TableState s, String handId, bool enabled) {
  if (s.handId != handId || s.view.leaveAfterHand == null) return s;
  return s.copyWith(view: s.view.copyWith(leaveAfterHand: enabled));
}
