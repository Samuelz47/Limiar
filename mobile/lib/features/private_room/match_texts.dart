/// Textos da partida entre amigos (`docs/05` §4.14). É o único lugar que traduz os códigos do
/// servidor, venham de uma recusa (`error.code`) ou de um aviso da sala (`notice.code`).
library;

import 'package:flutter/foundation.dart'
    show defaultTargetPlatform, TargetPlatform;

import '../../core/auth/store_platform.dart';
import '../../core/social/room_models.dart';
import '../shop/chips_texts.dart';

const String kMatchBotsNotice =
    'A mesa será completada com bots, que usam apelidos comuns como os dos jogadores.';
const String kMatchUnavailable = 'O jogo ainda não está disponível.';
const String kMatchRunning = 'Partida em andamento.';
const String kMatchRunningOut =
    'Partida em andamento. Você pode jogar a próxima.';
const String kRoomLost =
    'A sala acabou. As fichas que estavam na mesa voltaram ao seu saldo.';
const String kLeftForTable = 'Você saiu da sala ao sentar em outra mesa.';
const String kRoomChanged = 'A sala mudou. Confirmem de novo.';

/// O convidado resolve salvando a conta: o aviso ganha o botão.
bool needsSavedAccount(RoomRefusal? r) =>
    r?.code == 'STORE_ACCOUNT_REQUIRED' || r?.code == 'YOUR_ACCOUNT';

bool isLossLimit(RoomRefusal? r) =>
    r?.code == 'PRIVATE_LOSS_LIMIT' || r?.code == 'YOUR_LIMIT';

String _saveAccountText(StoreProvider provider) =>
    'Para jogar com fichas entre amigos, salve sua conta no '
    '${provider.serviceName}.';

/// Recompra recusada na mesa da sala, ou `null` se o código não é dela. Sem horário: ali o servidor
/// só manda o código.
String? rebuyRefusalText(String code) => switch (code) {
  'PRIVATE_LOSS_LIMIT' =>
    'Esta recompra passaria do limite de fichas perdidas em 24 horas na sala '
        'de amigos.',
  'STORE_ACCOUNT_REQUIRED' => _saveAccountText(
    defaultTargetPlatform == TargetPlatform.iOS
        ? StoreProvider.apple
        : StoreProvider.google,
  ),
  'CHIP_DEBT' || 'ENTRY_NOT_ALLOWED' => matchText(code),
  _ => null,
};

/// Recusa ou aviso com os dados que vieram junto. [now] e o horário saem no fuso do aparelho.
String? refusalText(
  RoomRefusal? r, {
  required StoreProvider provider,
  required DateTime now,
}) => switch (r?.code) {
  'STORE_ACCOUNT_REQUIRED' || 'YOUR_ACCOUNT' =>
    '${_saveAccountText(provider)} Você pode esperar na sala enquanto isso.',
  'PRIVATE_LOSS_LIMIT' || 'YOUR_LIMIT' => _limitText(r!, now),
  final code => matchText(code),
};

String _limitText(RoomRefusal r, DateTime now) {
  final limit = r.limit == null
      ? 'do limite de fichas perdidas'
      : 'do limite de ${fullChips(r.limit!)} fichas perdidas';
  final text = 'Esta entrada passaria $limit em 24 horas na sala de amigos.';
  final retry = r.retryAt;
  if (retry == null) return text;
  // Minuto seguinte: dizer antes da hora faria a pessoa ser recusada de novo.
  final at = DateTime.fromMillisecondsSinceEpoch(
    (retry / Duration.millisecondsPerMinute).ceil() *
        Duration.millisecondsPerMinute,
  );
  String two(int n) => '$n'.padLeft(2, '0');
  final sameDay =
      at.year == now.year && at.month == now.month && at.day == now.day;
  return '$text Você pode entrar de novo a partir de '
      '${sameDay ? 'hoje' : 'amanhã'}, ${two(at.hour)}:${two(at.minute)}.';
}

/// `null`: código que este app não conhece.
String? matchText(String? code) => switch (code) {
  'START_DECLINED' => 'Alguém não quis entrar agora. Ninguém pagou.',
  'START_EXPIRED' => 'Nem todos confirmaram a tempo. Ninguém pagou.',
  'START_CHANGED' || 'START_OVER' || 'ROOM_CHANGED' => kRoomChanged,
  'START_FAILED' => 'Não deu para começar com este grupo agora. Ninguém pagou.',
  'YOUR_BALANCE' ||
  'INSUFFICIENT_BALANCE' => 'Você não tem 200 fichas para entrar.',
  'YOU_ARE_SEATED' || 'SEATED' => 'Você já está em outra mesa ou na fila.',
  'YOUR_ENTRY' || 'ENTRY_NOT_ALLOWED' =>
    'Sua conta não pode entrar numa partida privada agora.',
  'YOUR_DEBT' || 'CHIP_DEBT' =>
    'Sua conta tem uma dívida de fichas. Por enquanto, ela não entra em '
        'partidas com amigos.',
  'NOT_ENOUGH_PEOPLE' => 'Faltam pessoas para começar.',
  'MATCH_IN_PROGRESS' => 'A partida já está em andamento.',
  'NOT_AVAILABLE' => kMatchUnavailable,
  'LEFT_FOR_TABLE' => kLeftForTable,
  _ => null,
};

/// Motivo do fim, ou `null` se o aviso não é de fim de partida.
String? matchEndText(String code) => switch (code) {
  'MATCH_FEW_PEOPLE' => 'A partida acabou: falta gente na mesa.',
  'MATCH_STOPPED' => 'A partida foi encerrada pelo servidor.',
  _ => null,
};

String chipsText(int n) => n == 1 ? '1 ficha' : '${fullChips(n)} fichas';

String returnedText(int n) =>
    '${chipsText(n)} ${n == 1 ? 'voltou' : 'voltaram'} ao seu saldo';

/// [seconds] até o prazo, pelo relógio do servidor.
String deadlineText(int seconds) => switch (seconds) {
  <= 0 => 'O tempo acabou.',
  1 => 'Falta 1 segundo.',
  _ => 'Faltam $seconds segundos.',
};
