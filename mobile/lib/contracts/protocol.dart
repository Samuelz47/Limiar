/// Constantes do contrato que os JSON Schemas não carregam (docs/03 §3.1 e §3.4).
///
/// Os DTOs ficam em `contracts.g.dart` (gerado). Valores de `type` dos eventos: [kEventTypes].
library;

/// `pv` enviado na conexão (`wss://…/hubs/table?access_token=<JWT>&pv=1`, docs/03 §3.1).
const int kProtocolVersion = 1;

/// `ErrorDto.reason` (docs/03 §3.4): detalha o `code` sem mudá-lo. Motivo desconhecido se ignora.
abstract final class ErrorReasons {
  static const String rebuyPending = 'REBUY_PENDING';
  static const String tableSuspended = 'TABLE_SUSPENDED';
}

/// `ServerNotice.code` (docs/03 §3.6). Código desconhecido se ignora.
abstract final class NoticeCodes {
  static const String tableSuspended = 'TABLE_SUSPENDED';
  static const String draining = 'DRAINING';
}

/// Códigos de `ErrorDto.code` (docs/03 §3.4). O texto da mensagem é sempre genérico: a UI
/// escolhe o texto em PT-BR pelo código, nunca exibe `message`.
abstract final class ErrorCodes {
  static const String notSeated = 'NOT_SEATED';
  static const String alreadySeated = 'ALREADY_SEATED';
  static const String insufficientBalance = 'INSUFFICIENT_BALANCE';
  static const String invalidBuyIn = 'INVALID_BUYIN';
  static const String wrongPhase = 'WRONG_PHASE';
  static const String notYourTurn = 'NOT_YOUR_TURN';
  static const String staleTurn = 'STALE_TURN';
  static const String illegalAction = 'ILLEGAL_ACTION';
  static const String invalidAmount = 'INVALID_AMOUNT';
  static const String rateLimited = 'RATE_LIMITED';
  static const String clientOutdated = 'CLIENT_OUTDATED';
  static const String entryNotAllowed = 'ENTRY_NOT_ALLOWED';
  static const String storeAccountRequired = 'STORE_ACCOUNT_REQUIRED';
  static const String chipDebt = 'CHIP_DEBT';
  static const String privateLossLimit = 'PRIVATE_LOSS_LIMIT';
  static const String serverDraining = 'SERVER_DRAINING';

  static const List<String> all = <String>[
    notSeated,
    alreadySeated,
    insufficientBalance,
    invalidBuyIn,
    wrongPhase,
    notYourTurn,
    staleTurn,
    illegalAction,
    invalidAmount,
    rateLimited,
    clientOutdated,
    entryNotAllowed,
    storeAccountRequired,
    chipDebt,
    privateLossLimit,
    serverDraining,
  ];
}
