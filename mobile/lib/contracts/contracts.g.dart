// GERADO por tools/gen_contracts.sh a partir de backend/src/Limiar.Contracts/schemas/*.json.
// NAO EDITE: mude o contrato (docs/03 + C#), regenere os schemas e rode o script.
//
// ignore_for_file: require_trailing_commas

import 'json_util.dart';

/// Valores de `BetAction` no fio (camelCase).
enum BetAction {
  allIn('allIn'),
  bet('bet'),
  call('call'),
  check('check'),
  fold('fold'),
  raise('raise');

  const BetAction(this.wire);

  final String wire;

  static BetAction fromWire(Object? value) {
    for (final v in BetAction.values) {
      if (v.wire == value) return v;
    }
    throw ContractFormatException('BetAction desconhecido: $value');
  }
}

/// Valores de `CardOrigin` no fio (camelCase).
enum CardOrigin {
  hit('hit'),
  reveal('reveal'),
  showdown('showdown');

  const CardOrigin(this.wire);

  final String wire;

  static CardOrigin fromWire(Object? value) {
    for (final v in CardOrigin.values) {
      if (v.wire == value) return v;
    }
    throw ContractFormatException('CardOrigin desconhecido: $value');
  }
}

/// Valores de `HitDecision` no fio (camelCase).
enum HitDecision {
  hit('hit'),
  stay('stay');

  const HitDecision(this.wire);

  final String wire;

  static HitDecision fromWire(Object? value) {
    for (final v in HitDecision.values) {
      if (v.wire == value) return v;
    }
    throw ContractFormatException('HitDecision desconhecido: $value');
  }
}

/// Valores de `HitPhaseEndReason` no fio (camelCase).
enum HitPhaseEndReason {
  allStayed('allStayed'),
  deckEmpty('deckEmpty');

  const HitPhaseEndReason(this.wire);

  final String wire;

  static HitPhaseEndReason fromWire(Object? value) {
    for (final v in HitPhaseEndReason.values) {
      if (v.wire == value) return v;
    }
    throw ContractFormatException('HitPhaseEndReason desconhecido: $value');
  }
}

/// Valores de `RemovalReason` no fio (camelCase).
enum RemovalReason {
  afk('afk'),
  broke('broke'),
  left('left'),
  sessionReplaced('sessionReplaced');

  const RemovalReason(this.wire);

  final String wire;

  static RemovalReason fromWire(Object? value) {
    for (final v in RemovalReason.values) {
      if (v.wire == value) return v;
    }
    throw ContractFormatException('RemovalReason desconhecido: $value');
  }
}

/// Valores de `SeatStatus` no fio (camelCase).
enum SeatStatus {
  active('active'),
  allIn('allIn'),
  empty('empty'),
  folded('folded'),
  sittingOut('sittingOut'),
  stayed('stayed'),
  waiting('waiting');

  const SeatStatus(this.wire);

  final String wire;

  static SeatStatus fromWire(Object? value) {
    for (final v in SeatStatus.values) {
      if (v.wire == value) return v;
    }
    throw ContractFormatException('SeatStatus desconhecido: $value');
  }
}

/// Ponto de partida de todo payload de evento do servidor (`EventEnvelope.payload`).
sealed class ServerEventPayload {
  const ServerEventPayload();

  Map<String, dynamic> toJson();
}

/// `type` que este cliente nao conhece (servidor mais novo). O estado nao o aplica.
final class UnknownEventPayload extends ServerEventPayload {
  const UnknownEventPayload(this.type, this.raw);

  final String type;
  final Object? raw;

  @override
  Map<String, dynamic> toJson() => raw is Map<String, dynamic>
      ? raw as Map<String, dynamic>
      : <String, dynamic>{};

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is UnknownEventPayload &&
          other.type == type &&
          deepEquals(other.raw, raw);

  @override
  int get hashCode => Object.hash(type, deepHash(raw));
}

/// União de cartas por forma (docs/03 §3.5): `slot` → própria; `faceUp: true` → aberta;
/// com `value` → própria fechada; senão fechada alheia. Mesma regra do `CardDtoConverter` do servidor.
sealed class CardDto {
  const CardDto();

  bool get faceUp;

  factory CardDto.fromJson(Map<String, dynamic> json) {
    if (json.containsKey('slot')) return OwnCardDto.fromJson(json);
    if (json['faceUp'] == true) return PublicCardDto.fromJson(json);
    if (json.containsKey('value')) return OwnCardDto.fromJson(json);
    return HiddenCardDto.fromJson(json);
  }

  Map<String, dynamic> toJson();
}

/// União de `legal` (docs/03 §3.5): `canHit` → Puxar/Parar; senão apostas.
sealed class LegalDto {
  const LegalDto();

  factory LegalDto.fromJson(Map<String, dynamic> json) =>
      json.containsKey('canHit')
      ? HitOrStayLegalDto.fromJson(json)
      : BettingLegalDto.fromJson(json);

  Map<String, dynamic> toJson();
}

/// Schema `event.AfkStrike`.
final class AfkStrikePayload extends ServerEventPayload {
  const AfkStrikePayload({required this.seat, required this.strikes});

  factory AfkStrikePayload.fromJson(Map<String, dynamic> json) =>
      AfkStrikePayload(
        seat: reqField(json, 'seat', asInt),
        strikes: reqField(json, 'strikes', asInt),
      );

  final int seat;
  final int strikes;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'strikes': strikes,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is AfkStrikePayload &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.strikes, strikes);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    AfkStrikePayload,
    deepHash(seat),
    deepHash(strikes),
  ]);

  @override
  String toString() => 'AfkStrikePayload(${toJson()})';
}

/// Schema `event.AntesPosted.posted[]`.
final class AntePostedDto {
  const AntePostedDto({
    required this.seat,
    required this.amount,
    required this.allIn,
    this.stack,
    this.handContrib,
    this.status,
  });

  factory AntePostedDto.fromJson(Map<String, dynamic> json) => AntePostedDto(
    seat: reqField(json, 'seat', asInt),
    amount: reqField(json, 'amount', asInt),
    allIn: reqField(json, 'allIn', asBool),
    stack: optField(json, 'stack', asInt),
    handContrib: optField(json, 'handContrib', asInt),
    status: optField(json, 'status', SeatStatus.fromWire),
  );

  final int seat;
  final int amount;
  final bool allIn;
  final int? stack;
  final int? handContrib;
  final SeatStatus? status;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'amount': amount,
    'allIn': allIn,
    if (stack case final v?) 'stack': v,
    if (handContrib case final v?) 'handContrib': v,
    if (status case final v?) 'status': v.wire,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is AntePostedDto &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.amount, amount) &&
          deepEquals(other.allIn, allIn) &&
          deepEquals(other.stack, stack) &&
          deepEquals(other.handContrib, handContrib) &&
          deepEquals(other.status, status);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    AntePostedDto,
    deepHash(seat),
    deepHash(amount),
    deepHash(allIn),
    deepHash(stack),
    deepHash(handContrib),
    deepHash(status),
  ]);

  @override
  String toString() => 'AntePostedDto(${toJson()})';
}

/// Schema `event.AntesPosted`.
final class AntesPostedPayload extends ServerEventPayload {
  const AntesPostedPayload({required this.posted, required this.pots});

  factory AntesPostedPayload.fromJson(Map<String, dynamic> json) =>
      AntesPostedPayload(
        posted: reqField(
          json,
          'posted',
          asList((v) => AntePostedDto.fromJson(asMap(v))),
        ),
        pots: reqField(json, 'pots', asList((v) => PotDto.fromJson(asMap(v)))),
      );

  final List<AntePostedDto> posted;
  final List<PotDto> pots;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'posted': [for (final e in posted) e.toJson()],
    'pots': [for (final e in pots) e.toJson()],
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is AntesPostedPayload &&
          deepEquals(other.posted, posted) &&
          deepEquals(other.pots, pots);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    AntesPostedPayload,
    deepHash(posted),
    deepHash(pots),
  ]);

  @override
  String toString() => 'AntesPostedPayload(${toJson()})';
}

/// Schema `event.BetPlaced`.
final class BetPlacedPayload extends ServerEventPayload {
  const BetPlacedPayload({
    required this.seat,
    required this.action,
    required this.chipsAdded,
    required this.roundContrib,
    required this.stack,
    required this.currentBet,
    required this.potTotal,
    required this.auto,
    this.handContrib,
    this.status,
  });

  factory BetPlacedPayload.fromJson(Map<String, dynamic> json) =>
      BetPlacedPayload(
        seat: reqField(json, 'seat', asInt),
        action: reqField(json, 'action', BetAction.fromWire),
        chipsAdded: reqField(json, 'chipsAdded', asInt),
        roundContrib: reqField(json, 'roundContrib', asInt),
        stack: reqField(json, 'stack', asInt),
        currentBet: reqField(json, 'currentBet', asInt),
        potTotal: reqField(json, 'potTotal', asInt),
        auto: reqField(json, 'auto', asBool),
        handContrib: optField(json, 'handContrib', asInt),
        status: optField(json, 'status', SeatStatus.fromWire),
      );

  final int seat;
  final BetAction action;
  final int chipsAdded;
  final int roundContrib;
  final int stack;
  final int currentBet;
  final int potTotal;
  final bool auto;
  final int? handContrib;
  final SeatStatus? status;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'action': action.wire,
    'chipsAdded': chipsAdded,
    'roundContrib': roundContrib,
    'stack': stack,
    'currentBet': currentBet,
    'potTotal': potTotal,
    'auto': auto,
    if (handContrib case final v?) 'handContrib': v,
    if (status case final v?) 'status': v.wire,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is BetPlacedPayload &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.action, action) &&
          deepEquals(other.chipsAdded, chipsAdded) &&
          deepEquals(other.roundContrib, roundContrib) &&
          deepEquals(other.stack, stack) &&
          deepEquals(other.currentBet, currentBet) &&
          deepEquals(other.potTotal, potTotal) &&
          deepEquals(other.auto, auto) &&
          deepEquals(other.handContrib, handContrib) &&
          deepEquals(other.status, status);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    BetPlacedPayload,
    deepHash(seat),
    deepHash(action),
    deepHash(chipsAdded),
    deepHash(roundContrib),
    deepHash(stack),
    deepHash(currentBet),
    deepHash(potTotal),
    deepHash(auto),
    deepHash(handContrib),
    deepHash(status),
  ]);

  @override
  String toString() => 'BetPlacedPayload(${toJson()})';
}

/// Schema `common.Legal.betting`.
final class BettingLegalDto implements LegalDto {
  const BettingLegalDto({
    required this.canCheck,
    required this.callAmount,
    required this.canFold,
    required this.minBet,
    required this.minRaiseTo,
    required this.maxRaiseTo,
    required this.allInAmount,
    this.halfPotTo,
    this.potTo,
  });

  factory BettingLegalDto.fromJson(Map<String, dynamic> json) =>
      BettingLegalDto(
        canCheck: reqField(json, 'canCheck', asBool),
        callAmount: reqField(json, 'callAmount', asInt),
        canFold: reqField(json, 'canFold', asBool),
        minBet: optField(json, 'minBet', asInt),
        minRaiseTo: optField(json, 'minRaiseTo', asInt),
        maxRaiseTo: optField(json, 'maxRaiseTo', asInt),
        allInAmount: optField(json, 'allInAmount', asInt),
        halfPotTo: optField(json, 'halfPotTo', asInt),
        potTo: optField(json, 'potTo', asInt),
      );

  final bool canCheck;
  final int callAmount;
  final bool canFold;
  final int? minBet;
  final int? minRaiseTo;
  final int? maxRaiseTo;
  final int? allInAmount;
  final int? halfPotTo;
  final int? potTo;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'canCheck': canCheck,
    'callAmount': callAmount,
    'canFold': canFold,
    'minBet': minBet,
    'minRaiseTo': minRaiseTo,
    'maxRaiseTo': maxRaiseTo,
    'allInAmount': allInAmount,
    if (halfPotTo case final v?) 'halfPotTo': v,
    if (potTo case final v?) 'potTo': v,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is BettingLegalDto &&
          deepEquals(other.canCheck, canCheck) &&
          deepEquals(other.callAmount, callAmount) &&
          deepEquals(other.canFold, canFold) &&
          deepEquals(other.minBet, minBet) &&
          deepEquals(other.minRaiseTo, minRaiseTo) &&
          deepEquals(other.maxRaiseTo, maxRaiseTo) &&
          deepEquals(other.allInAmount, allInAmount) &&
          deepEquals(other.halfPotTo, halfPotTo) &&
          deepEquals(other.potTo, potTo);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    BettingLegalDto,
    deepHash(canCheck),
    deepHash(callAmount),
    deepHash(canFold),
    deepHash(minBet),
    deepHash(minRaiseTo),
    deepHash(maxRaiseTo),
    deepHash(allInAmount),
    deepHash(halfPotTo),
    deepHash(potTo),
  ]);

  @override
  String toString() => 'BettingLegalDto(${toJson()})';
}

/// Schema `event.BettingRoundEnded`.
final class BettingRoundEndedPayload extends ServerEventPayload {
  const BettingRoundEndedPayload({
    required this.round,
    required this.uncalledReturned,
    required this.pots,
    this.seats,
  });

  factory BettingRoundEndedPayload.fromJson(Map<String, dynamic> json) =>
      BettingRoundEndedPayload(
        round: reqField(json, 'round', asInt),
        uncalledReturned: reqField(
          json,
          'uncalledReturned',
          asList((v) => UncalledReturnedDto.fromJson(asMap(v))),
        ),
        pots: reqField(json, 'pots', asList((v) => PotDto.fromJson(asMap(v)))),
        seats: optField(
          json,
          'seats',
          asList((v) => SeatChipsDto.fromJson(asMap(v))),
        ),
      );

  final int round;
  final List<UncalledReturnedDto> uncalledReturned;
  final List<PotDto> pots;
  final List<SeatChipsDto>? seats;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'round': round,
    'uncalledReturned': [for (final e in uncalledReturned) e.toJson()],
    'pots': [for (final e in pots) e.toJson()],
    if (seats case final v?) 'seats': [for (final e in v) e.toJson()],
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is BettingRoundEndedPayload &&
          deepEquals(other.round, round) &&
          deepEquals(other.uncalledReturned, uncalledReturned) &&
          deepEquals(other.pots, pots) &&
          deepEquals(other.seats, seats);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    BettingRoundEndedPayload,
    deepHash(round),
    deepHash(uncalledReturned),
    deepHash(pots),
    deepHash(seats),
  ]);

  @override
  String toString() => 'BettingRoundEndedPayload(${toJson()})';
}

/// Schema `command.CancelMatchmaking`.
final class CancelMatchmakingCommand {
  const CancelMatchmakingCommand({required this.commandId});

  factory CancelMatchmakingCommand.fromJson(Map<String, dynamic> json) =>
      CancelMatchmakingCommand(
        commandId: reqField(json, 'commandId', asString),
      );

  final String commandId;

  Map<String, dynamic> toJson() => <String, dynamic>{'commandId': commandId};

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is CancelMatchmakingCommand &&
          deepEquals(other.commandId, commandId);

  @override
  int get hashCode =>
      Object.hashAll(<Object?>[CancelMatchmakingCommand, deepHash(commandId)]);

  @override
  String toString() => 'CancelMatchmakingCommand(${toJson()})';
}

/// Schema `event.CardsDealt.private`.
final class CardsDealtPayload extends ServerEventPayload {
  const CardsDealtPayload({required this.yourCards, required this.deckCount});

  factory CardsDealtPayload.fromJson(Map<String, dynamic> json) =>
      CardsDealtPayload(
        yourCards: optField(
          json,
          'yourCards',
          asList((v) => OwnCardDto.fromJson(asMap(v))),
        ),
        deckCount: reqField(json, 'deckCount', asInt),
      );

  final List<OwnCardDto>? yourCards;
  final int deckCount;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'yourCards': switch (yourCards) {
      final v? => [for (final e in v) e.toJson()],
      null => null,
    },
    'deckCount': deckCount,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is CardsDealtPayload &&
          deepEquals(other.yourCards, yourCards) &&
          deepEquals(other.deckCount, deckCount);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    CardsDealtPayload,
    deepHash(yourCards),
    deepHash(deckCount),
  ]);

  @override
  String toString() => 'CardsDealtPayload(${toJson()})';
}

/// Schema `event.CardsRevealed.private`.
final class CardsRevealedPayload extends ServerEventPayload {
  const CardsRevealedPayload({required this.reveals});

  factory CardsRevealedPayload.fromJson(Map<String, dynamic> json) =>
      CardsRevealedPayload(
        reveals: reqField(
          json,
          'reveals',
          asList((v) => RevealDto.fromJson(asMap(v))),
        ),
      );

  final List<RevealDto> reveals;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'reveals': [for (final e in reveals) e.toJson()],
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is CardsRevealedPayload && deepEquals(other.reveals, reveals);

  @override
  int get hashCode =>
      Object.hashAll(<Object?>[CardsRevealedPayload, deepHash(reveals)]);

  @override
  String toString() => 'CardsRevealedPayload(${toJson()})';
}

/// Schema `command.ChooseReveal`.
final class ChooseRevealCommand {
  const ChooseRevealCommand({
    required this.commandId,
    required this.tableId,
    required this.handId,
    required this.slot,
  });

  factory ChooseRevealCommand.fromJson(Map<String, dynamic> json) =>
      ChooseRevealCommand(
        commandId: reqField(json, 'commandId', asString),
        tableId: reqField(json, 'tableId', asString),
        handId: reqField(json, 'handId', asString),
        slot: reqField(json, 'slot', asInt),
      );

  final String commandId;
  final String tableId;
  final String handId;
  final int slot;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'commandId': commandId,
    'tableId': tableId,
    'handId': handId,
    'slot': slot,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is ChooseRevealCommand &&
          deepEquals(other.commandId, commandId) &&
          deepEquals(other.tableId, tableId) &&
          deepEquals(other.handId, handId) &&
          deepEquals(other.slot, slot);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    ChooseRevealCommand,
    deepHash(commandId),
    deepHash(tableId),
    deepHash(handId),
    deepHash(slot),
  ]);

  @override
  String toString() => 'ChooseRevealCommand(${toJson()})';
}

/// Schema `event.ClientOutdated`.
final class ClientOutdatedPayload extends ServerEventPayload {
  const ClientOutdatedPayload();

  factory ClientOutdatedPayload.fromJson(Map<String, dynamic> json) =>
      const ClientOutdatedPayload();

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{};

  @override
  bool operator ==(Object other) =>
      identical(this, other) || other is ClientOutdatedPayload;

  @override
  int get hashCode => runtimeType.hashCode;

  @override
  String toString() => 'ClientOutdatedPayload(${toJson()})';
}

/// Schema `envelope.CommandAck`.
final class CommandAck {
  const CommandAck({
    required this.ok,
    required this.commandId,
    this.stateVersion,
    this.error,
  });

  factory CommandAck.fromJson(Map<String, dynamic> json) => CommandAck(
    ok: reqField(json, 'ok', asBool),
    commandId: reqField(json, 'commandId', asString),
    stateVersion: optField(json, 'stateVersion', asInt),
    error: optField(json, 'error', (v) => ErrorDto.fromJson(asMap(v))),
  );

  final bool ok;
  final String commandId;
  final int? stateVersion;
  final ErrorDto? error;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'ok': ok,
    'commandId': commandId,
    if (stateVersion case final v?) 'stateVersion': v,
    if (error case final v?) 'error': v.toJson(),
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is CommandAck &&
          deepEquals(other.ok, ok) &&
          deepEquals(other.commandId, commandId) &&
          deepEquals(other.stateVersion, stateVersion) &&
          deepEquals(other.error, error);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    CommandAck,
    deepHash(ok),
    deepHash(commandId),
    deepHash(stateVersion),
    deepHash(error),
  ]);

  @override
  String toString() => 'CommandAck(${toJson()})';
}

/// Schema `envelope.CommandAck.error`.
final class ErrorDto {
  const ErrorDto({required this.code, required this.message, this.reason});

  factory ErrorDto.fromJson(Map<String, dynamic> json) => ErrorDto(
    code: reqField(json, 'code', asString),
    message: reqField(json, 'message', asString),
    reason: optField(json, 'reason', asString),
  );

  final String code;
  final String message;
  final String? reason;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'code': code,
    'message': message,
    if (reason case final v?) 'reason': v,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is ErrorDto &&
          deepEquals(other.code, code) &&
          deepEquals(other.message, message) &&
          deepEquals(other.reason, reason);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    ErrorDto,
    deepHash(code),
    deepHash(message),
    deepHash(reason),
  ]);

  @override
  String toString() => 'ErrorDto(${toJson()})';
}

/// Schema `envelope.EventEnvelope`.
final class EventEnvelope {
  const EventEnvelope({
    required this.type,
    required this.tableId,
    required this.handId,
    required this.stateVersion,
    required this.serverTime,
    required this.payload,
  });

  factory EventEnvelope.fromJson(Map<String, dynamic> json) => EventEnvelope(
    type: reqField(json, 'type', asString),
    tableId: reqField(json, 'tableId', asString),
    handId: optField(json, 'handId', asString),
    stateVersion: reqField(json, 'stateVersion', asInt),
    serverTime: reqField(json, 'serverTime', asInt),
    payload: decodeEventPayload(asString(json['type']), json['payload']),
  );

  final String type;
  final String tableId;
  final String? handId;
  final int stateVersion;
  final int serverTime;
  final ServerEventPayload payload;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'type': type,
    'tableId': tableId,
    'handId': handId,
    'stateVersion': stateVersion,
    'serverTime': serverTime,
    'payload': payload.toJson(),
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is EventEnvelope &&
          deepEquals(other.type, type) &&
          deepEquals(other.tableId, tableId) &&
          deepEquals(other.handId, handId) &&
          deepEquals(other.stateVersion, stateVersion) &&
          deepEquals(other.serverTime, serverTime) &&
          deepEquals(other.payload, payload);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    EventEnvelope,
    deepHash(type),
    deepHash(tableId),
    deepHash(handId),
    deepHash(stateVersion),
    deepHash(serverTime),
    deepHash(payload),
  ]);

  @override
  String toString() => 'EventEnvelope(${toJson()})';
}

/// Schema `event.HandEnded`.
final class HandEndedPayload extends ServerEventPayload {
  const HandEndedPayload({required this.nextHandAt, this.payoutAt});

  factory HandEndedPayload.fromJson(Map<String, dynamic> json) =>
      HandEndedPayload(
        nextHandAt: reqField(json, 'nextHandAt', asInt),
        payoutAt: optField(json, 'payoutAt', asInt),
      );

  final int nextHandAt;
  final int? payoutAt;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'nextHandAt': nextHandAt,
    if (payoutAt case final v?) 'payoutAt': v,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is HandEndedPayload &&
          deepEquals(other.nextHandAt, nextHandAt) &&
          deepEquals(other.payoutAt, payoutAt);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    HandEndedPayload,
    deepHash(nextHandAt),
    deepHash(payoutAt),
  ]);

  @override
  String toString() => 'HandEndedPayload(${toJson()})';
}

/// Schema `event.TableSnapshot.private.ending`.
final class HandEndingDto {
  const HandEndingDto({required this.payoutAt, required this.nextHandAt});

  factory HandEndingDto.fromJson(Map<String, dynamic> json) => HandEndingDto(
    payoutAt: reqField(json, 'payoutAt', asInt),
    nextHandAt: reqField(json, 'nextHandAt', asInt),
  );

  final int payoutAt;
  final int nextHandAt;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'payoutAt': payoutAt,
    'nextHandAt': nextHandAt,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is HandEndingDto &&
          deepEquals(other.payoutAt, payoutAt) &&
          deepEquals(other.nextHandAt, nextHandAt);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    HandEndingDto,
    deepHash(payoutAt),
    deepHash(nextHandAt),
  ]);

  @override
  String toString() => 'HandEndingDto(${toJson()})';
}

/// Schema `event.PotsAwarded.results[]`.
final class HandResultDto {
  const HandResultDto({
    required this.seat,
    required this.contributed,
    required this.received,
    required this.net,
    required this.stackBeforePayout,
    required this.outcome,
  });

  factory HandResultDto.fromJson(Map<String, dynamic> json) => HandResultDto(
    seat: reqField(json, 'seat', asInt),
    contributed: reqField(json, 'contributed', asInt),
    received: reqField(json, 'received', asInt),
    net: reqField(json, 'net', asInt),
    stackBeforePayout: reqField(json, 'stackBeforePayout', asInt),
    outcome: reqField(json, 'outcome', asString),
  );

  final int seat;
  final int contributed;
  final int received;
  final int net;
  final int stackBeforePayout;
  final String outcome;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'contributed': contributed,
    'received': received,
    'net': net,
    'stackBeforePayout': stackBeforePayout,
    'outcome': outcome,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is HandResultDto &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.contributed, contributed) &&
          deepEquals(other.received, received) &&
          deepEquals(other.net, net) &&
          deepEquals(other.stackBeforePayout, stackBeforePayout) &&
          deepEquals(other.outcome, outcome);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    HandResultDto,
    deepHash(seat),
    deepHash(contributed),
    deepHash(received),
    deepHash(net),
    deepHash(stackBeforePayout),
    deepHash(outcome),
  ]);

  @override
  String toString() => 'HandResultDto(${toJson()})';
}

/// Schema `event.HandStarted`.
final class HandStartedPayload extends ServerEventPayload {
  const HandStartedPayload({
    required this.handNumber,
    required this.buttonSeat,
    required this.firstToActSeat,
    required this.ante,
    required this.participants,
    required this.deckCount,
  });

  factory HandStartedPayload.fromJson(Map<String, dynamic> json) =>
      HandStartedPayload(
        handNumber: reqField(json, 'handNumber', asInt),
        buttonSeat: reqField(json, 'buttonSeat', asInt),
        firstToActSeat: reqField(json, 'firstToActSeat', asInt),
        ante: reqField(json, 'ante', asInt),
        participants: reqField(json, 'participants', asList(asInt)),
        deckCount: reqField(json, 'deckCount', asInt),
      );

  final int handNumber;
  final int buttonSeat;
  final int firstToActSeat;
  final int ante;
  final List<int> participants;
  final int deckCount;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'handNumber': handNumber,
    'buttonSeat': buttonSeat,
    'firstToActSeat': firstToActSeat,
    'ante': ante,
    'participants': participants,
    'deckCount': deckCount,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is HandStartedPayload &&
          deepEquals(other.handNumber, handNumber) &&
          deepEquals(other.buttonSeat, buttonSeat) &&
          deepEquals(other.firstToActSeat, firstToActSeat) &&
          deepEquals(other.ante, ante) &&
          deepEquals(other.participants, participants) &&
          deepEquals(other.deckCount, deckCount);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    HandStartedPayload,
    deepHash(handNumber),
    deepHash(buttonSeat),
    deepHash(firstToActSeat),
    deepHash(ante),
    deepHash(participants),
    deepHash(deckCount),
  ]);

  @override
  String toString() => 'HandStartedPayload(${toJson()})';
}

/// Schema `common.Card.hidden`.
final class HiddenCardDto implements CardDto {
  const HiddenCardDto({this.faceUp = false});

  factory HiddenCardDto.fromJson(Map<String, dynamic> json) =>
      HiddenCardDto(faceUp: optField(json, 'faceUp', asBool) ?? false);

  @override
  final bool faceUp;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{'faceUp': faceUp};

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is HiddenCardDto && deepEquals(other.faceUp, faceUp);

  @override
  int get hashCode =>
      Object.hashAll(<Object?>[HiddenCardDto, deepHash(faceUp)]);

  @override
  String toString() => 'HiddenCardDto(${toJson()})';
}

/// Schema `command.HitOrStay`.
final class HitOrStayCommand {
  const HitOrStayCommand({
    required this.commandId,
    required this.tableId,
    required this.handId,
    required this.turnId,
    required this.decision,
  });

  factory HitOrStayCommand.fromJson(Map<String, dynamic> json) =>
      HitOrStayCommand(
        commandId: reqField(json, 'commandId', asString),
        tableId: reqField(json, 'tableId', asString),
        handId: reqField(json, 'handId', asString),
        turnId: reqField(json, 'turnId', asInt),
        decision: reqField(json, 'decision', HitDecision.fromWire),
      );

  final String commandId;
  final String tableId;
  final String handId;
  final int turnId;
  final HitDecision decision;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'commandId': commandId,
    'tableId': tableId,
    'handId': handId,
    'turnId': turnId,
    'decision': decision.wire,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is HitOrStayCommand &&
          deepEquals(other.commandId, commandId) &&
          deepEquals(other.tableId, tableId) &&
          deepEquals(other.handId, handId) &&
          deepEquals(other.turnId, turnId) &&
          deepEquals(other.decision, decision);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    HitOrStayCommand,
    deepHash(commandId),
    deepHash(tableId),
    deepHash(handId),
    deepHash(turnId),
    deepHash(decision),
  ]);

  @override
  String toString() => 'HitOrStayCommand(${toJson()})';
}

/// Schema `common.Legal.hitOrStay`.
final class HitOrStayLegalDto implements LegalDto {
  const HitOrStayLegalDto({required this.canHit, required this.canStay});

  factory HitOrStayLegalDto.fromJson(Map<String, dynamic> json) =>
      HitOrStayLegalDto(
        canHit: reqField(json, 'canHit', asBool),
        canStay: reqField(json, 'canStay', asBool),
      );

  final bool canHit;
  final bool canStay;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'canHit': canHit,
    'canStay': canStay,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is HitOrStayLegalDto &&
          deepEquals(other.canHit, canHit) &&
          deepEquals(other.canStay, canStay);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    HitOrStayLegalDto,
    deepHash(canHit),
    deepHash(canStay),
  ]);

  @override
  String toString() => 'HitOrStayLegalDto(${toJson()})';
}

/// Schema `event.HitPhaseEnded`.
final class HitPhaseEndedPayload extends ServerEventPayload {
  const HitPhaseEndedPayload({required this.reason});

  factory HitPhaseEndedPayload.fromJson(Map<String, dynamic> json) =>
      HitPhaseEndedPayload(
        reason: reqField(json, 'reason', HitPhaseEndReason.fromWire),
      );

  final HitPhaseEndReason reason;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{'reason': reason.wire};

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is HitPhaseEndedPayload && deepEquals(other.reason, reason);

  @override
  int get hashCode =>
      Object.hashAll(<Object?>[HitPhaseEndedPayload, deepHash(reason)]);

  @override
  String toString() => 'HitPhaseEndedPayload(${toJson()})';
}

/// Schema `command.JoinMatchmaking`.
final class JoinMatchmakingCommand {
  const JoinMatchmakingCommand({
    required this.commandId,
    required this.tier,
    required this.buyIn,
  });

  factory JoinMatchmakingCommand.fromJson(Map<String, dynamic> json) =>
      JoinMatchmakingCommand(
        commandId: reqField(json, 'commandId', asString),
        tier: reqField(json, 'tier', asString),
        buyIn: reqField(json, 'buyIn', asInt),
      );

  final String commandId;
  final String tier;
  final int buyIn;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'commandId': commandId,
    'tier': tier,
    'buyIn': buyIn,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is JoinMatchmakingCommand &&
          deepEquals(other.commandId, commandId) &&
          deepEquals(other.tier, tier) &&
          deepEquals(other.buyIn, buyIn);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    JoinMatchmakingCommand,
    deepHash(commandId),
    deepHash(tier),
    deepHash(buyIn),
  ]);

  @override
  String toString() => 'JoinMatchmakingCommand(${toJson()})';
}

/// Schema `command.LeaveSettledHand`.
final class LeaveSettledHandCommand {
  const LeaveSettledHandCommand({
    required this.commandId,
    required this.tableId,
    required this.handId,
  });

  factory LeaveSettledHandCommand.fromJson(Map<String, dynamic> json) =>
      LeaveSettledHandCommand(
        commandId: reqField(json, 'commandId', asString),
        tableId: reqField(json, 'tableId', asString),
        handId: reqField(json, 'handId', asString),
      );

  final String commandId;
  final String tableId;
  final String handId;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'commandId': commandId,
    'tableId': tableId,
    'handId': handId,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is LeaveSettledHandCommand &&
          deepEquals(other.commandId, commandId) &&
          deepEquals(other.tableId, tableId) &&
          deepEquals(other.handId, handId);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    LeaveSettledHandCommand,
    deepHash(commandId),
    deepHash(tableId),
    deepHash(handId),
  ]);

  @override
  String toString() => 'LeaveSettledHandCommand(${toJson()})';
}

/// Schema `command.LeaveTable`.
final class LeaveTableCommand {
  const LeaveTableCommand({required this.commandId, required this.tableId});

  factory LeaveTableCommand.fromJson(Map<String, dynamic> json) =>
      LeaveTableCommand(
        commandId: reqField(json, 'commandId', asString),
        tableId: reqField(json, 'tableId', asString),
      );

  final String commandId;
  final String tableId;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'commandId': commandId,
    'tableId': tableId,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is LeaveTableCommand &&
          deepEquals(other.commandId, commandId) &&
          deepEquals(other.tableId, tableId);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    LeaveTableCommand,
    deepHash(commandId),
    deepHash(tableId),
  ]);

  @override
  String toString() => 'LeaveTableCommand(${toJson()})';
}

/// Schema `event.LimitRolled`.
final class LimitRolledPayload extends ServerEventPayload {
  const LimitRolledPayload({required this.limit});

  factory LimitRolledPayload.fromJson(Map<String, dynamic> json) =>
      LimitRolledPayload(limit: reqField(json, 'limit', asInt));

  final int limit;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{'limit': limit};

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is LimitRolledPayload && deepEquals(other.limit, limit);

  @override
  int get hashCode =>
      Object.hashAll(<Object?>[LimitRolledPayload, deepHash(limit)]);

  @override
  String toString() => 'LimitRolledPayload(${toJson()})';
}

/// Schema `common.Card.own`.
final class OwnCardDto implements CardDto {
  const OwnCardDto({
    required this.value,
    required this.slot,
    this.origin,
    this.faceUp = false,
  });

  factory OwnCardDto.fromJson(Map<String, dynamic> json) => OwnCardDto(
    value: reqField(json, 'value', asInt),
    slot: reqField(json, 'slot', asInt),
    origin: optField(json, 'origin', CardOrigin.fromWire),
    faceUp: optField(json, 'faceUp', asBool) ?? false,
  );

  final int value;
  final int slot;
  final CardOrigin? origin;
  @override
  final bool faceUp;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'value': value,
    'slot': slot,
    if (origin case final v?) 'origin': v.wire,
    'faceUp': faceUp,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is OwnCardDto &&
          deepEquals(other.value, value) &&
          deepEquals(other.slot, slot) &&
          deepEquals(other.origin, origin) &&
          deepEquals(other.faceUp, faceUp);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    OwnCardDto,
    deepHash(value),
    deepHash(slot),
    deepHash(origin),
    deepHash(faceUp),
  ]);

  @override
  String toString() => 'OwnCardDto(${toJson()})';
}

/// Schema `command.PlaceBet`.
final class PlaceBetCommand {
  const PlaceBetCommand({
    required this.commandId,
    required this.tableId,
    required this.handId,
    required this.turnId,
    required this.action,
    this.amount,
  });

  factory PlaceBetCommand.fromJson(Map<String, dynamic> json) =>
      PlaceBetCommand(
        commandId: reqField(json, 'commandId', asString),
        tableId: reqField(json, 'tableId', asString),
        handId: reqField(json, 'handId', asString),
        turnId: reqField(json, 'turnId', asInt),
        action: reqField(json, 'action', BetAction.fromWire),
        amount: optField(json, 'amount', asInt),
      );

  final String commandId;
  final String tableId;
  final String handId;
  final int turnId;
  final BetAction action;
  final int? amount;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'commandId': commandId,
    'tableId': tableId,
    'handId': handId,
    'turnId': turnId,
    'action': action.wire,
    if (amount case final v?) 'amount': v,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is PlaceBetCommand &&
          deepEquals(other.commandId, commandId) &&
          deepEquals(other.tableId, tableId) &&
          deepEquals(other.handId, handId) &&
          deepEquals(other.turnId, turnId) &&
          deepEquals(other.action, action) &&
          deepEquals(other.amount, amount);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    PlaceBetCommand,
    deepHash(commandId),
    deepHash(tableId),
    deepHash(handId),
    deepHash(turnId),
    deepHash(action),
    deepHash(amount),
  ]);

  @override
  String toString() => 'PlaceBetCommand(${toJson()})';
}

/// Schema `event.PlayerHit`.
final class PlayerHitPayload extends ServerEventPayload {
  const PlayerHitPayload({
    required this.seat,
    required this.card,
    required this.cardCount,
    required this.deckCount,
  });

  factory PlayerHitPayload.fromJson(Map<String, dynamic> json) =>
      PlayerHitPayload(
        seat: reqField(json, 'seat', asInt),
        card: reqField(json, 'card', (v) => PublicCardDto.fromJson(asMap(v))),
        cardCount: reqField(json, 'cardCount', asInt),
        deckCount: reqField(json, 'deckCount', asInt),
      );

  final int seat;
  final PublicCardDto card;
  final int cardCount;
  final int deckCount;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'card': card.toJson(),
    'cardCount': cardCount,
    'deckCount': deckCount,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is PlayerHitPayload &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.card, card) &&
          deepEquals(other.cardCount, cardCount) &&
          deepEquals(other.deckCount, deckCount);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    PlayerHitPayload,
    deepHash(seat),
    deepHash(card),
    deepHash(cardCount),
    deepHash(deckCount),
  ]);

  @override
  String toString() => 'PlayerHitPayload(${toJson()})';
}

/// Schema `event.PlayerReady`.
final class PlayerReadyPayload extends ServerEventPayload {
  const PlayerReadyPayload({required this.seat});

  factory PlayerReadyPayload.fromJson(Map<String, dynamic> json) =>
      PlayerReadyPayload(seat: reqField(json, 'seat', asInt));

  final int seat;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{'seat': seat};

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is PlayerReadyPayload && deepEquals(other.seat, seat);

  @override
  int get hashCode =>
      Object.hashAll(<Object?>[PlayerReadyPayload, deepHash(seat)]);

  @override
  String toString() => 'PlayerReadyPayload(${toJson()})';
}

/// Schema `event.PlayerRemoved`.
final class PlayerRemovedPayload extends ServerEventPayload {
  const PlayerRemovedPayload({required this.seat, required this.reason});

  factory PlayerRemovedPayload.fromJson(Map<String, dynamic> json) =>
      PlayerRemovedPayload(
        seat: reqField(json, 'seat', asInt),
        reason: reqField(json, 'reason', RemovalReason.fromWire),
      );

  final int seat;
  final RemovalReason reason;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'reason': reason.wire,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is PlayerRemovedPayload &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.reason, reason);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    PlayerRemovedPayload,
    deepHash(seat),
    deepHash(reason),
  ]);

  @override
  String toString() => 'PlayerRemovedPayload(${toJson()})';
}

/// Schema `event.PlayerStayed`.
final class PlayerStayedPayload extends ServerEventPayload {
  const PlayerStayedPayload({required this.seat, required this.auto});

  factory PlayerStayedPayload.fromJson(Map<String, dynamic> json) =>
      PlayerStayedPayload(
        seat: reqField(json, 'seat', asInt),
        auto: reqField(json, 'auto', asBool),
      );

  final int seat;
  final bool auto;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'auto': auto,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is PlayerStayedPayload &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.auto, auto);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    PlayerStayedPayload,
    deepHash(seat),
    deepHash(auto),
  ]);

  @override
  String toString() => 'PlayerStayedPayload(${toJson()})';
}

/// Schema `event.PotsAwarded.pots[]`.
final class PotAwardDto {
  const PotAwardDto({
    required this.index,
    required this.amount,
    required this.eligibleSeats,
    required this.winners,
  });

  factory PotAwardDto.fromJson(Map<String, dynamic> json) => PotAwardDto(
    index: reqField(json, 'index', asInt),
    amount: reqField(json, 'amount', asInt),
    eligibleSeats: reqField(json, 'eligibleSeats', asList(asInt)),
    winners: reqField(
      json,
      'winners',
      asList((v) => UncalledReturnedDto.fromJson(asMap(v))),
    ),
  );

  final int index;
  final int amount;
  final List<int> eligibleSeats;
  final List<UncalledReturnedDto> winners;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'index': index,
    'amount': amount,
    'eligibleSeats': eligibleSeats,
    'winners': [for (final e in winners) e.toJson()],
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is PotAwardDto &&
          deepEquals(other.index, index) &&
          deepEquals(other.amount, amount) &&
          deepEquals(other.eligibleSeats, eligibleSeats) &&
          deepEquals(other.winners, winners);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    PotAwardDto,
    deepHash(index),
    deepHash(amount),
    deepHash(eligibleSeats),
    deepHash(winners),
  ]);

  @override
  String toString() => 'PotAwardDto(${toJson()})';
}

/// Schema `common.Pot`.
final class PotDto {
  const PotDto({
    required this.index,
    required this.amount,
    required this.eligibleSeats,
  });

  factory PotDto.fromJson(Map<String, dynamic> json) => PotDto(
    index: reqField(json, 'index', asInt),
    amount: reqField(json, 'amount', asInt),
    eligibleSeats: reqField(json, 'eligibleSeats', asList(asInt)),
  );

  final int index;
  final int amount;
  final List<int> eligibleSeats;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'index': index,
    'amount': amount,
    'eligibleSeats': eligibleSeats,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is PotDto &&
          deepEquals(other.index, index) &&
          deepEquals(other.amount, amount) &&
          deepEquals(other.eligibleSeats, eligibleSeats);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    PotDto,
    deepHash(index),
    deepHash(amount),
    deepHash(eligibleSeats),
  ]);

  @override
  String toString() => 'PotDto(${toJson()})';
}

/// Schema `event.PotsAwarded`.
final class PotsAwardedPayload extends ServerEventPayload {
  const PotsAwardedPayload({
    required this.byForfeit,
    required this.pots,
    required this.stacks,
    this.results,
  });

  factory PotsAwardedPayload.fromJson(Map<String, dynamic> json) =>
      PotsAwardedPayload(
        byForfeit: reqField(json, 'byForfeit', asBool),
        pots: reqField(
          json,
          'pots',
          asList((v) => PotAwardDto.fromJson(asMap(v))),
        ),
        stacks: reqField(
          json,
          'stacks',
          asList((v) => StackDto.fromJson(asMap(v))),
        ),
        results: optField(
          json,
          'results',
          asList((v) => HandResultDto.fromJson(asMap(v))),
        ),
      );

  final bool byForfeit;
  final List<PotAwardDto> pots;
  final List<StackDto> stacks;
  final List<HandResultDto>? results;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'byForfeit': byForfeit,
    'pots': [for (final e in pots) e.toJson()],
    'stacks': [for (final e in stacks) e.toJson()],
    if (results case final v?) 'results': [for (final e in v) e.toJson()],
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is PotsAwardedPayload &&
          deepEquals(other.byForfeit, byForfeit) &&
          deepEquals(other.pots, pots) &&
          deepEquals(other.stacks, stacks) &&
          deepEquals(other.results, results);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    PotsAwardedPayload,
    deepHash(byForfeit),
    deepHash(pots),
    deepHash(stacks),
    deepHash(results),
  ]);

  @override
  String toString() => 'PotsAwardedPayload(${toJson()})';
}

/// Schema `common.Card.public`.
final class PublicCardDto implements CardDto {
  const PublicCardDto({
    required this.value,
    required this.origin,
    this.faceUp = true,
  });

  factory PublicCardDto.fromJson(Map<String, dynamic> json) => PublicCardDto(
    value: reqField(json, 'value', asInt),
    origin: reqField(json, 'origin', CardOrigin.fromWire),
    faceUp: optField(json, 'faceUp', asBool) ?? true,
  );

  final int value;
  final CardOrigin origin;
  @override
  final bool faceUp;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'value': value,
    'origin': origin.wire,
    'faceUp': faceUp,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is PublicCardDto &&
          deepEquals(other.value, value) &&
          deepEquals(other.origin, origin) &&
          deepEquals(other.faceUp, faceUp);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    PublicCardDto,
    deepHash(value),
    deepHash(origin),
    deepHash(faceUp),
  ]);

  @override
  String toString() => 'PublicCardDto(${toJson()})';
}

/// Schema `command.Rebuy`.
final class RebuyCommand {
  const RebuyCommand({
    required this.commandId,
    required this.tableId,
    required this.amount,
  });

  factory RebuyCommand.fromJson(Map<String, dynamic> json) => RebuyCommand(
    commandId: reqField(json, 'commandId', asString),
    tableId: reqField(json, 'tableId', asString),
    amount: reqField(json, 'amount', asInt),
  );

  final String commandId;
  final String tableId;
  final int amount;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'commandId': commandId,
    'tableId': tableId,
    'amount': amount,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is RebuyCommand &&
          deepEquals(other.commandId, commandId) &&
          deepEquals(other.tableId, tableId) &&
          deepEquals(other.amount, amount);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    RebuyCommand,
    deepHash(commandId),
    deepHash(tableId),
    deepHash(amount),
  ]);

  @override
  String toString() => 'RebuyCommand(${toJson()})';
}

/// Schema `event.RebuyOffer.private`.
final class RebuyOfferPayload extends ServerEventPayload {
  const RebuyOfferPayload({
    required this.deadline,
    required this.min,
    required this.max,
    required this.walletBalance,
  });

  factory RebuyOfferPayload.fromJson(Map<String, dynamic> json) =>
      RebuyOfferPayload(
        deadline: reqField(json, 'deadline', asInt),
        min: reqField(json, 'min', asInt),
        max: reqField(json, 'max', asInt),
        walletBalance: reqField(json, 'walletBalance', asInt),
      );

  final int deadline;
  final int min;
  final int max;
  final int walletBalance;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'deadline': deadline,
    'min': min,
    'max': max,
    'walletBalance': walletBalance,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is RebuyOfferPayload &&
          deepEquals(other.deadline, deadline) &&
          deepEquals(other.min, min) &&
          deepEquals(other.max, max) &&
          deepEquals(other.walletBalance, walletBalance);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    RebuyOfferPayload,
    deepHash(deadline),
    deepHash(min),
    deepHash(max),
    deepHash(walletBalance),
  ]);

  @override
  String toString() => 'RebuyOfferPayload(${toJson()})';
}

/// Schema `envelope.ResyncAck`.
final class ResyncAck {
  const ResyncAck({
    required this.ok,
    required this.commandId,
    required this.payload,
    this.stateVersion,
    this.error,
  });

  factory ResyncAck.fromJson(Map<String, dynamic> json) => ResyncAck(
    ok: reqField(json, 'ok', asBool),
    commandId: reqField(json, 'commandId', asString),
    payload: optField(json, 'payload', (v) => EventEnvelope.fromJson(asMap(v))),
    stateVersion: optField(json, 'stateVersion', asInt),
    error: optField(json, 'error', (v) => ErrorDto.fromJson(asMap(v))),
  );

  final bool ok;
  final String commandId;
  final EventEnvelope? payload;
  final int? stateVersion;
  final ErrorDto? error;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'ok': ok,
    'commandId': commandId,
    'payload': switch (payload) {
      final v? => v.toJson(),
      null => null,
    },
    if (stateVersion case final v?) 'stateVersion': v,
    if (error case final v?) 'error': v.toJson(),
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is ResyncAck &&
          deepEquals(other.ok, ok) &&
          deepEquals(other.commandId, commandId) &&
          deepEquals(other.payload, payload) &&
          deepEquals(other.stateVersion, stateVersion) &&
          deepEquals(other.error, error);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    ResyncAck,
    deepHash(ok),
    deepHash(commandId),
    deepHash(payload),
    deepHash(stateVersion),
    deepHash(error),
  ]);

  @override
  String toString() => 'ResyncAck(${toJson()})';
}

/// Schema `command.Resync`.
final class ResyncCommand {
  const ResyncCommand({required this.tableId});

  factory ResyncCommand.fromJson(Map<String, dynamic> json) =>
      ResyncCommand(tableId: reqField(json, 'tableId', asString));

  final String tableId;

  Map<String, dynamic> toJson() => <String, dynamic>{'tableId': tableId};

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is ResyncCommand && deepEquals(other.tableId, tableId);

  @override
  int get hashCode =>
      Object.hashAll(<Object?>[ResyncCommand, deepHash(tableId)]);

  @override
  String toString() => 'ResyncCommand(${toJson()})';
}

/// Schema `event.TableSnapshot.private.reveal.yourChoice`.
final class RevealChoiceDto {
  const RevealChoiceDto({required this.slot});

  factory RevealChoiceDto.fromJson(Map<String, dynamic> json) =>
      RevealChoiceDto(slot: optField(json, 'slot', asInt));

  final int? slot;

  Map<String, dynamic> toJson() => <String, dynamic>{'slot': slot};

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is RevealChoiceDto && deepEquals(other.slot, slot);

  @override
  int get hashCode =>
      Object.hashAll(<Object?>[RevealChoiceDto, deepHash(slot)]);

  @override
  String toString() => 'RevealChoiceDto(${toJson()})';
}

/// Schema `event.CardsRevealed.private.reveals[]`.
final class RevealDto {
  const RevealDto({
    required this.seat,
    required this.value,
    required this.auto,
    this.slot,
  });

  factory RevealDto.fromJson(Map<String, dynamic> json) => RevealDto(
    seat: reqField(json, 'seat', asInt),
    value: reqField(json, 'value', asInt),
    auto: reqField(json, 'auto', asBool),
    slot: optField(json, 'slot', asInt),
  );

  final int seat;
  final int value;
  final bool auto;
  final int? slot;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'value': value,
    'auto': auto,
    if (slot case final v?) 'slot': v,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is RevealDto &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.value, value) &&
          deepEquals(other.auto, auto) &&
          deepEquals(other.slot, slot);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    RevealDto,
    deepHash(seat),
    deepHash(value),
    deepHash(auto),
    deepHash(slot),
  ]);

  @override
  String toString() => 'RevealDto(${toJson()})';
}

/// Schema `event.RevealPhaseStarted`.
final class RevealPhaseStartedPayload extends ServerEventPayload {
  const RevealPhaseStartedPayload({required this.deadline});

  factory RevealPhaseStartedPayload.fromJson(Map<String, dynamic> json) =>
      RevealPhaseStartedPayload(deadline: reqField(json, 'deadline', asInt));

  final int deadline;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{'deadline': deadline};

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is RevealPhaseStartedPayload &&
          deepEquals(other.deadline, deadline);

  @override
  int get hashCode =>
      Object.hashAll(<Object?>[RevealPhaseStartedPayload, deepHash(deadline)]);

  @override
  String toString() => 'RevealPhaseStartedPayload(${toJson()})';
}

/// Schema `event.TableSnapshot.private.reveal`.
final class RevealWindowDto {
  const RevealWindowDto({
    required this.deadline,
    required this.readySeats,
    required this.yourChoice,
  });

  factory RevealWindowDto.fromJson(Map<String, dynamic> json) =>
      RevealWindowDto(
        deadline: reqField(json, 'deadline', asInt),
        readySeats: reqField(json, 'readySeats', asList(asInt)),
        yourChoice: optField(
          json,
          'yourChoice',
          (v) => RevealChoiceDto.fromJson(asMap(v)),
        ),
      );

  final int deadline;
  final List<int> readySeats;
  final RevealChoiceDto? yourChoice;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'deadline': deadline,
    'readySeats': readySeats,
    'yourChoice': switch (yourChoice) {
      final v? => v.toJson(),
      null => null,
    },
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is RevealWindowDto &&
          deepEquals(other.deadline, deadline) &&
          deepEquals(other.readySeats, readySeats) &&
          deepEquals(other.yourChoice, yourChoice);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    RevealWindowDto,
    deepHash(deadline),
    deepHash(readySeats),
    deepHash(yourChoice),
  ]);

  @override
  String toString() => 'RevealWindowDto(${toJson()})';
}

/// Schema `event.SeatChanged`.
final class SeatChangedPayload extends ServerEventPayload {
  const SeatChangedPayload({required this.seat, this.handCleared});

  factory SeatChangedPayload.fromJson(Map<String, dynamic> json) =>
      SeatChangedPayload(
        seat: reqField(json, 'seat', (v) => SeatDto.fromJson(asMap(v))),
        handCleared: optField(json, 'handCleared', asBool),
      );

  final SeatDto seat;
  final bool? handCleared;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat.toJson(),
    if (handCleared case final v?) 'handCleared': v,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is SeatChangedPayload &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.handCleared, handCleared);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    SeatChangedPayload,
    deepHash(seat),
    deepHash(handCleared),
  ]);

  @override
  String toString() => 'SeatChangedPayload(${toJson()})';
}

/// Schema `event.BettingRoundEnded.seats[]`.
final class SeatChipsDto {
  const SeatChipsDto({
    required this.seat,
    required this.stack,
    required this.handContrib,
    required this.status,
  });

  factory SeatChipsDto.fromJson(Map<String, dynamic> json) => SeatChipsDto(
    seat: reqField(json, 'seat', asInt),
    stack: reqField(json, 'stack', asInt),
    handContrib: reqField(json, 'handContrib', asInt),
    status: reqField(json, 'status', SeatStatus.fromWire),
  );

  final int seat;
  final int stack;
  final int handContrib;
  final SeatStatus status;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'stack': stack,
    'handContrib': handContrib,
    'status': status.wire,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is SeatChipsDto &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.stack, stack) &&
          deepEquals(other.handContrib, handContrib) &&
          deepEquals(other.status, status);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    SeatChipsDto,
    deepHash(seat),
    deepHash(stack),
    deepHash(handContrib),
    deepHash(status),
  ]);

  @override
  String toString() => 'SeatChipsDto(${toJson()})';
}

/// Schema `common.Seat`.
final class SeatDto {
  const SeatDto({
    required this.seat,
    required this.status,
    this.playerId,
    this.displayName,
    this.avatarSku,
    this.cardBackSku,
    this.stack,
    this.roundContrib,
    this.handContrib,
    this.afkStrikes,
    this.isYou,
    this.cards,
  });

  factory SeatDto.fromJson(Map<String, dynamic> json) => SeatDto(
    seat: reqField(json, 'seat', asInt),
    status: reqField(json, 'status', SeatStatus.fromWire),
    playerId: optField(json, 'playerId', asString),
    displayName: optField(json, 'displayName', asString),
    avatarSku: optField(json, 'avatarSku', asString),
    cardBackSku: optField(json, 'cardBackSku', asString),
    stack: optField(json, 'stack', asInt),
    roundContrib: optField(json, 'roundContrib', asInt),
    handContrib: optField(json, 'handContrib', asInt),
    afkStrikes: optField(json, 'afkStrikes', asInt),
    isYou: optField(json, 'isYou', asBool),
    cards: optField(json, 'cards', asList((v) => CardDto.fromJson(asMap(v)))),
  );

  final int seat;
  final SeatStatus status;
  final String? playerId;
  final String? displayName;
  final String? avatarSku;
  final String? cardBackSku;
  final int? stack;
  final int? roundContrib;
  final int? handContrib;
  final int? afkStrikes;
  final bool? isYou;
  final List<CardDto>? cards;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'status': status.wire,
    if (playerId case final v?) 'playerId': v,
    if (displayName case final v?) 'displayName': v,
    if (avatarSku case final v?) 'avatarSku': v,
    if (cardBackSku case final v?) 'cardBackSku': v,
    if (stack case final v?) 'stack': v,
    if (roundContrib case final v?) 'roundContrib': v,
    if (handContrib case final v?) 'handContrib': v,
    if (afkStrikes case final v?) 'afkStrikes': v,
    if (isYou case final v?) 'isYou': v,
    if (cards case final v?) 'cards': [for (final c in v) c.toJson()],
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is SeatDto &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.status, status) &&
          deepEquals(other.playerId, playerId) &&
          deepEquals(other.displayName, displayName) &&
          deepEquals(other.avatarSku, avatarSku) &&
          deepEquals(other.cardBackSku, cardBackSku) &&
          deepEquals(other.stack, stack) &&
          deepEquals(other.roundContrib, roundContrib) &&
          deepEquals(other.handContrib, handContrib) &&
          deepEquals(other.afkStrikes, afkStrikes) &&
          deepEquals(other.isYou, isYou) &&
          deepEquals(other.cards, cards);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    SeatDto,
    deepHash(seat),
    deepHash(status),
    deepHash(playerId),
    deepHash(displayName),
    deepHash(avatarSku),
    deepHash(cardBackSku),
    deepHash(stack),
    deepHash(roundContrib),
    deepHash(handContrib),
    deepHash(afkStrikes),
    deepHash(isYou),
    deepHash(cards),
  ]);

  @override
  String toString() => 'SeatDto(${toJson()})';
}

/// Schema `event.ServerNotice`.
final class ServerNoticePayload extends ServerEventPayload {
  const ServerNoticePayload({required this.code, required this.message});

  factory ServerNoticePayload.fromJson(Map<String, dynamic> json) =>
      ServerNoticePayload(
        code: reqField(json, 'code', asString),
        message: reqField(json, 'message', asString),
      );

  final String code;
  final String message;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'code': code,
    'message': message,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is ServerNoticePayload &&
          deepEquals(other.code, code) &&
          deepEquals(other.message, message);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    ServerNoticePayload,
    deepHash(code),
    deepHash(message),
  ]);

  @override
  String toString() => 'ServerNoticePayload(${toJson()})';
}

/// Schema `event.SessionReplaced`.
final class SessionReplacedPayload extends ServerEventPayload {
  const SessionReplacedPayload();

  factory SessionReplacedPayload.fromJson(Map<String, dynamic> json) =>
      const SessionReplacedPayload();

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{};

  @override
  bool operator ==(Object other) =>
      identical(this, other) || other is SessionReplacedPayload;

  @override
  int get hashCode => runtimeType.hashCode;

  @override
  String toString() => 'SessionReplacedPayload(${toJson()})';
}

/// Schema `command.SetLeaveAfterHand`.
final class SetLeaveAfterHandCommand {
  const SetLeaveAfterHandCommand({
    required this.commandId,
    required this.tableId,
    required this.handId,
    required this.enabled,
  });

  factory SetLeaveAfterHandCommand.fromJson(Map<String, dynamic> json) =>
      SetLeaveAfterHandCommand(
        commandId: reqField(json, 'commandId', asString),
        tableId: reqField(json, 'tableId', asString),
        handId: reqField(json, 'handId', asString),
        enabled: reqField(json, 'enabled', asBool),
      );

  final String commandId;
  final String tableId;
  final String handId;
  final bool enabled;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'commandId': commandId,
    'tableId': tableId,
    'handId': handId,
    'enabled': enabled,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is SetLeaveAfterHandCommand &&
          deepEquals(other.commandId, commandId) &&
          deepEquals(other.tableId, tableId) &&
          deepEquals(other.handId, handId) &&
          deepEquals(other.enabled, enabled);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    SetLeaveAfterHandCommand,
    deepHash(commandId),
    deepHash(tableId),
    deepHash(handId),
    deepHash(enabled),
  ]);

  @override
  String toString() => 'SetLeaveAfterHandCommand(${toJson()})';
}

/// Schema `event.ShowdownRevealed.hands[]`.
final class ShowdownHandDto {
  const ShowdownHandDto({
    required this.seat,
    required this.cards,
    required this.total,
    required this.busted,
    required this.cardCount,
    required this.rank,
  });

  factory ShowdownHandDto.fromJson(Map<String, dynamic> json) =>
      ShowdownHandDto(
        seat: reqField(json, 'seat', asInt),
        cards: reqField(
          json,
          'cards',
          asList((v) => PublicCardDto.fromJson(asMap(v))),
        ),
        total: reqField(json, 'total', asInt),
        busted: reqField(json, 'busted', asBool),
        cardCount: reqField(json, 'cardCount', asInt),
        rank: reqField(json, 'rank', asInt),
      );

  final int seat;
  final List<PublicCardDto> cards;
  final int total;
  final bool busted;
  final int cardCount;
  final int rank;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'cards': [for (final e in cards) e.toJson()],
    'total': total,
    'busted': busted,
    'cardCount': cardCount,
    'rank': rank,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is ShowdownHandDto &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.cards, cards) &&
          deepEquals(other.total, total) &&
          deepEquals(other.busted, busted) &&
          deepEquals(other.cardCount, cardCount) &&
          deepEquals(other.rank, rank);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    ShowdownHandDto,
    deepHash(seat),
    deepHash(cards),
    deepHash(total),
    deepHash(busted),
    deepHash(cardCount),
    deepHash(rank),
  ]);

  @override
  String toString() => 'ShowdownHandDto(${toJson()})';
}

/// Schema `event.ShowdownRevealed`.
final class ShowdownRevealedPayload extends ServerEventPayload {
  const ShowdownRevealedPayload({required this.limit, required this.hands});

  factory ShowdownRevealedPayload.fromJson(Map<String, dynamic> json) =>
      ShowdownRevealedPayload(
        limit: reqField(json, 'limit', asInt),
        hands: reqField(
          json,
          'hands',
          asList((v) => ShowdownHandDto.fromJson(asMap(v))),
        ),
      );

  final int limit;
  final List<ShowdownHandDto> hands;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'limit': limit,
    'hands': [for (final e in hands) e.toJson()],
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is ShowdownRevealedPayload &&
          deepEquals(other.limit, limit) &&
          deepEquals(other.hands, hands);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    ShowdownRevealedPayload,
    deepHash(limit),
    deepHash(hands),
  ]);

  @override
  String toString() => 'ShowdownRevealedPayload(${toJson()})';
}

/// Schema `event.PotsAwarded.stacks[]`.
final class StackDto {
  const StackDto({required this.seat, required this.stack});

  factory StackDto.fromJson(Map<String, dynamic> json) => StackDto(
    seat: reqField(json, 'seat', asInt),
    stack: reqField(json, 'stack', asInt),
  );

  final int seat;
  final int stack;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'stack': stack,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is StackDto &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.stack, stack);

  @override
  int get hashCode =>
      Object.hashAll(<Object?>[StackDto, deepHash(seat), deepHash(stack)]);

  @override
  String toString() => 'StackDto(${toJson()})';
}

/// Schema `envelope.SyncClockAck`.
final class SyncClockAck {
  const SyncClockAck({
    required this.ok,
    required this.commandId,
    required this.payload,
    this.stateVersion,
    this.error,
  });

  factory SyncClockAck.fromJson(Map<String, dynamic> json) => SyncClockAck(
    ok: reqField(json, 'ok', asBool),
    commandId: reqField(json, 'commandId', asString),
    payload: optField(
      json,
      'payload',
      (v) => SyncClockResult.fromJson(asMap(v)),
    ),
    stateVersion: optField(json, 'stateVersion', asInt),
    error: optField(json, 'error', (v) => ErrorDto.fromJson(asMap(v))),
  );

  final bool ok;
  final String commandId;
  final SyncClockResult? payload;
  final int? stateVersion;
  final ErrorDto? error;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'ok': ok,
    'commandId': commandId,
    'payload': switch (payload) {
      final v? => v.toJson(),
      null => null,
    },
    if (stateVersion case final v?) 'stateVersion': v,
    if (error case final v?) 'error': v.toJson(),
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is SyncClockAck &&
          deepEquals(other.ok, ok) &&
          deepEquals(other.commandId, commandId) &&
          deepEquals(other.payload, payload) &&
          deepEquals(other.stateVersion, stateVersion) &&
          deepEquals(other.error, error);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    SyncClockAck,
    deepHash(ok),
    deepHash(commandId),
    deepHash(payload),
    deepHash(stateVersion),
    deepHash(error),
  ]);

  @override
  String toString() => 'SyncClockAck(${toJson()})';
}

/// Schema `command.SyncClock`.
final class SyncClockCommand {
  const SyncClockCommand({required this.clientTime});

  factory SyncClockCommand.fromJson(Map<String, dynamic> json) =>
      SyncClockCommand(clientTime: reqField(json, 'clientTime', asInt));

  final int clientTime;

  Map<String, dynamic> toJson() => <String, dynamic>{'clientTime': clientTime};

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is SyncClockCommand && deepEquals(other.clientTime, clientTime);

  @override
  int get hashCode =>
      Object.hashAll(<Object?>[SyncClockCommand, deepHash(clientTime)]);

  @override
  String toString() => 'SyncClockCommand(${toJson()})';
}

/// Schema `envelope.SyncClockAck.payload`.
final class SyncClockResult {
  const SyncClockResult({required this.serverTime});

  factory SyncClockResult.fromJson(Map<String, dynamic> json) =>
      SyncClockResult(serverTime: reqField(json, 'serverTime', asInt));

  final int serverTime;

  Map<String, dynamic> toJson() => <String, dynamic>{'serverTime': serverTime};

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is SyncClockResult && deepEquals(other.serverTime, serverTime);

  @override
  int get hashCode =>
      Object.hashAll(<Object?>[SyncClockResult, deepHash(serverTime)]);

  @override
  String toString() => 'SyncClockResult(${toJson()})';
}

/// Schema `event.TableSnapshot.private`.
final class TableSnapshotPayload extends ServerEventPayload {
  const TableSnapshotPayload({
    required this.protocolVersion,
    required this.tier,
    required this.ante,
    required this.phase,
    required this.step,
    required this.buttonSeat,
    required this.handNumber,
    required this.limit,
    required this.deckCount,
    required this.yourSeat,
    required this.seats,
    required this.pots,
    required this.turn,
    required this.reveal,
    required this.currentBet,
    this.ending,
    this.results,
    this.leaveAfterHand,
    this.privateTable,
  });

  factory TableSnapshotPayload.fromJson(
    Map<String, dynamic> json,
  ) => TableSnapshotPayload(
    protocolVersion: reqField(json, 'protocolVersion', asInt),
    tier: reqField(json, 'tier', asString),
    ante: reqField(json, 'ante', asInt),
    phase: reqField(json, 'phase', asString),
    step: optField(json, 'step', asString),
    buttonSeat: optField(json, 'buttonSeat', asInt),
    handNumber: optField(json, 'handNumber', asInt),
    limit: optField(json, 'limit', asInt),
    deckCount: reqField(json, 'deckCount', asInt),
    yourSeat: reqField(json, 'yourSeat', asInt),
    seats: reqField(json, 'seats', asList((v) => SeatDto.fromJson(asMap(v)))),
    pots: reqField(json, 'pots', asList((v) => PotDto.fromJson(asMap(v)))),
    turn: optField(json, 'turn', (v) => TurnDto.fromJson(asMap(v))),
    reveal: optField(json, 'reveal', (v) => RevealWindowDto.fromJson(asMap(v))),
    currentBet: reqField(json, 'currentBet', asInt),
    ending: optField(json, 'ending', (v) => HandEndingDto.fromJson(asMap(v))),
    results: optField(
      json,
      'results',
      asList((v) => HandResultDto.fromJson(asMap(v))),
    ),
    leaveAfterHand: optField(json, 'leaveAfterHand', asBool),
    privateTable: optField(json, 'privateTable', asBool),
  );

  final int protocolVersion;
  final String tier;
  final int ante;
  final String phase;
  final String? step;
  final int? buttonSeat;
  final int? handNumber;
  final int? limit;
  final int deckCount;
  final int yourSeat;
  final List<SeatDto> seats;
  final List<PotDto> pots;
  final TurnDto? turn;
  final RevealWindowDto? reveal;
  final int currentBet;
  final HandEndingDto? ending;
  final List<HandResultDto>? results;
  final bool? leaveAfterHand;
  final bool? privateTable;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'protocolVersion': protocolVersion,
    'tier': tier,
    'ante': ante,
    'phase': phase,
    'step': step,
    'buttonSeat': buttonSeat,
    'handNumber': handNumber,
    'limit': limit,
    'deckCount': deckCount,
    'yourSeat': yourSeat,
    'seats': [for (final e in seats) e.toJson()],
    'pots': [for (final e in pots) e.toJson()],
    'turn': switch (turn) {
      final v? => v.toJson(),
      null => null,
    },
    'reveal': switch (reveal) {
      final v? => v.toJson(),
      null => null,
    },
    'currentBet': currentBet,
    if (ending case final v?) 'ending': v.toJson(),
    if (results case final v?) 'results': [for (final e in v) e.toJson()],
    if (leaveAfterHand case final v?) 'leaveAfterHand': v,
    if (privateTable case final v?) 'privateTable': v,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is TableSnapshotPayload &&
          deepEquals(other.protocolVersion, protocolVersion) &&
          deepEquals(other.tier, tier) &&
          deepEquals(other.ante, ante) &&
          deepEquals(other.phase, phase) &&
          deepEquals(other.step, step) &&
          deepEquals(other.buttonSeat, buttonSeat) &&
          deepEquals(other.handNumber, handNumber) &&
          deepEquals(other.limit, limit) &&
          deepEquals(other.deckCount, deckCount) &&
          deepEquals(other.yourSeat, yourSeat) &&
          deepEquals(other.seats, seats) &&
          deepEquals(other.pots, pots) &&
          deepEquals(other.turn, turn) &&
          deepEquals(other.reveal, reveal) &&
          deepEquals(other.currentBet, currentBet) &&
          deepEquals(other.ending, ending) &&
          deepEquals(other.results, results) &&
          deepEquals(other.leaveAfterHand, leaveAfterHand) &&
          deepEquals(other.privateTable, privateTable);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    TableSnapshotPayload,
    deepHash(protocolVersion),
    deepHash(tier),
    deepHash(ante),
    deepHash(phase),
    deepHash(step),
    deepHash(buttonSeat),
    deepHash(handNumber),
    deepHash(limit),
    deepHash(deckCount),
    deepHash(yourSeat),
    deepHash(seats),
    deepHash(pots),
    deepHash(turn),
    deepHash(reveal),
    deepHash(currentBet),
    deepHash(ending),
    deepHash(results),
    deepHash(leaveAfterHand),
    deepHash(privateTable),
  ]);

  @override
  String toString() => 'TableSnapshotPayload(${toJson()})';
}

/// Schema `event.TableSnapshot.private.turn`.
final class TurnDto {
  const TurnDto({
    required this.turnId,
    required this.seat,
    required this.phase,
    required this.bettingRound,
    required this.deadline,
    required this.legal,
  });

  factory TurnDto.fromJson(Map<String, dynamic> json) => TurnDto(
    turnId: reqField(json, 'turnId', asInt),
    seat: reqField(json, 'seat', asInt),
    phase: reqField(json, 'phase', asString),
    bettingRound: optField(json, 'bettingRound', asInt),
    deadline: reqField(json, 'deadline', asInt),
    legal: optField(json, 'legal', (v) => LegalDto.fromJson(asMap(v))),
  );

  final int turnId;
  final int seat;
  final String phase;
  final int? bettingRound;
  final int deadline;
  final LegalDto? legal;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'turnId': turnId,
    'seat': seat,
    'phase': phase,
    'bettingRound': bettingRound,
    'deadline': deadline,
    'legal': switch (legal) {
      final v? => v.toJson(),
      null => null,
    },
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is TurnDto &&
          deepEquals(other.turnId, turnId) &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.phase, phase) &&
          deepEquals(other.bettingRound, bettingRound) &&
          deepEquals(other.deadline, deadline) &&
          deepEquals(other.legal, legal);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    TurnDto,
    deepHash(turnId),
    deepHash(seat),
    deepHash(phase),
    deepHash(bettingRound),
    deepHash(deadline),
    deepHash(legal),
  ]);

  @override
  String toString() => 'TurnDto(${toJson()})';
}

/// Schema `event.TurnStarted.private`.
final class TurnStartedPayload extends ServerEventPayload {
  const TurnStartedPayload({
    required this.turnId,
    required this.seat,
    required this.phase,
    required this.bettingRound,
    required this.deadline,
    required this.legal,
  });

  factory TurnStartedPayload.fromJson(Map<String, dynamic> json) =>
      TurnStartedPayload(
        turnId: reqField(json, 'turnId', asInt),
        seat: reqField(json, 'seat', asInt),
        phase: reqField(json, 'phase', asString),
        bettingRound: optField(json, 'bettingRound', asInt),
        deadline: reqField(json, 'deadline', asInt),
        legal: optField(json, 'legal', (v) => LegalDto.fromJson(asMap(v))),
      );

  final int turnId;
  final int seat;
  final String phase;
  final int? bettingRound;
  final int deadline;
  final LegalDto? legal;

  @override
  Map<String, dynamic> toJson() => <String, dynamic>{
    'turnId': turnId,
    'seat': seat,
    'phase': phase,
    'bettingRound': bettingRound,
    'deadline': deadline,
    'legal': switch (legal) {
      final v? => v.toJson(),
      null => null,
    },
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is TurnStartedPayload &&
          deepEquals(other.turnId, turnId) &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.phase, phase) &&
          deepEquals(other.bettingRound, bettingRound) &&
          deepEquals(other.deadline, deadline) &&
          deepEquals(other.legal, legal);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    TurnStartedPayload,
    deepHash(turnId),
    deepHash(seat),
    deepHash(phase),
    deepHash(bettingRound),
    deepHash(deadline),
    deepHash(legal),
  ]);

  @override
  String toString() => 'TurnStartedPayload(${toJson()})';
}

/// Schema `event.BettingRoundEnded.uncalledReturned[]`.
final class UncalledReturnedDto {
  const UncalledReturnedDto({required this.seat, required this.amount});

  factory UncalledReturnedDto.fromJson(Map<String, dynamic> json) =>
      UncalledReturnedDto(
        seat: reqField(json, 'seat', asInt),
        amount: reqField(json, 'amount', asInt),
      );

  final int seat;
  final int amount;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'seat': seat,
    'amount': amount,
  };

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is UncalledReturnedDto &&
          deepEquals(other.seat, seat) &&
          deepEquals(other.amount, amount);

  @override
  int get hashCode => Object.hashAll(<Object?>[
    UncalledReturnedDto,
    deepHash(seat),
    deepHash(amount),
  ]);

  @override
  String toString() => 'UncalledReturnedDto(${toJson()})';
}

/// `type` do envelope → leitor do payload. Gerado dos `event.*.json`.
const List<String> kEventTypes = <String>[
  'AfkStrike',
  'AntesPosted',
  'BetPlaced',
  'BettingRoundEnded',
  'CardsDealt',
  'CardsRevealed',
  'ClientOutdated',
  'HandEnded',
  'HandStarted',
  'HitPhaseEnded',
  'LimitRolled',
  'PlayerHit',
  'PlayerReady',
  'PlayerRemoved',
  'PlayerStayed',
  'PotsAwarded',
  'RebuyOffer',
  'RevealPhaseStarted',
  'SeatChanged',
  'ServerNotice',
  'SessionReplaced',
  'ShowdownRevealed',
  'TableSnapshot',
  'TurnStarted',
];

/// Lê o `payload` de um `Event` pelo `type`. Tipo desconhecido vira [UnknownEventPayload].
ServerEventPayload decodeEventPayload(String type, Object? payload) {
  switch (type) {
    case 'AfkStrike':
      return AfkStrikePayload.fromJson(asMap(payload));
    case 'AntesPosted':
      return AntesPostedPayload.fromJson(asMap(payload));
    case 'BetPlaced':
      return BetPlacedPayload.fromJson(asMap(payload));
    case 'BettingRoundEnded':
      return BettingRoundEndedPayload.fromJson(asMap(payload));
    case 'CardsDealt':
      return CardsDealtPayload.fromJson(asMap(payload));
    case 'CardsRevealed':
      return CardsRevealedPayload.fromJson(asMap(payload));
    case 'ClientOutdated':
      return ClientOutdatedPayload.fromJson(asMap(payload));
    case 'HandEnded':
      return HandEndedPayload.fromJson(asMap(payload));
    case 'HandStarted':
      return HandStartedPayload.fromJson(asMap(payload));
    case 'HitPhaseEnded':
      return HitPhaseEndedPayload.fromJson(asMap(payload));
    case 'LimitRolled':
      return LimitRolledPayload.fromJson(asMap(payload));
    case 'PlayerHit':
      return PlayerHitPayload.fromJson(asMap(payload));
    case 'PlayerReady':
      return PlayerReadyPayload.fromJson(asMap(payload));
    case 'PlayerRemoved':
      return PlayerRemovedPayload.fromJson(asMap(payload));
    case 'PlayerStayed':
      return PlayerStayedPayload.fromJson(asMap(payload));
    case 'PotsAwarded':
      return PotsAwardedPayload.fromJson(asMap(payload));
    case 'RebuyOffer':
      return RebuyOfferPayload.fromJson(asMap(payload));
    case 'RevealPhaseStarted':
      return RevealPhaseStartedPayload.fromJson(asMap(payload));
    case 'SeatChanged':
      return SeatChangedPayload.fromJson(asMap(payload));
    case 'ServerNotice':
      return ServerNoticePayload.fromJson(asMap(payload));
    case 'SessionReplaced':
      return SessionReplacedPayload.fromJson(asMap(payload));
    case 'ShowdownRevealed':
      return ShowdownRevealedPayload.fromJson(asMap(payload));
    case 'TableSnapshot':
      return TableSnapshotPayload.fromJson(asMap(payload));
    case 'TurnStarted':
      return TurnStartedPayload.fromJson(asMap(payload));
    default:
      return UnknownEventPayload(type, payload);
  }
}
