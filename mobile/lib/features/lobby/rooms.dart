/// Salas do lobby (`docs/02` §2). Espelho de `backend/src/Limiar.Server/config/economy.json`
/// (`rooms`): `test/features/lobby/rooms_test.dart` lê o JSON e falha se divergir.
///
/// Só exibição e escolha de buy-in. Quem valida saldo e buy-in é o servidor (`INSUFFICIENT_BALANCE`,
/// `INVALID_BUYIN`); o app nunca decide se o jogador pode entrar (`AGENTS.md` §4, regra 1).
/// Com o servidor ligado, o lobby usa `GET /api/rooms` (`ProfileApi.rooms`) e esta lista é só o
/// fallback e a fonte dos nomes (P-110).
library;

final class RoomConfig {
  const RoomConfig({
    required this.tier,
    required this.name,
    required this.ante,
    required this.minBuyIn,
    required this.maxBuyIn,
    required this.minBalance,
    this.playersOnline,
  });

  /// Identificador enviado em `JoinMatchmaking.tier`.
  final String tier;

  /// Nome na UI (PT-BR).
  final String name;
  final int ante;
  final int minBuyIn;
  final int maxBuyIn;
  final int minBalance;

  /// Assentos ocupados no tier (`/api/rooms`); `null` quando vem da tabela local.
  final int? playersOnline;

  /// Atalhos de buy-in: mínimo, meio e máximo da sala.
  List<int> get buyInPresets => <int>[
    minBuyIn,
    (minBuyIn + maxBuyIn) ~/ 2,
    maxBuyIn,
  ];
}

const List<RoomConfig> kRooms = <RoomConfig>[
  RoomConfig(
    tier: 'rookie',
    name: 'Novato',
    ante: 10,
    minBuyIn: 200,
    maxBuyIn: 1000,
    minBalance: 200,
  ),
  RoomConfig(
    tier: 'mid',
    name: 'Intermediária',
    ante: 50,
    minBuyIn: 1000,
    maxBuyIn: 5000,
    minBalance: 1000,
  ),
  RoomConfig(
    tier: 'high',
    name: 'Alta',
    ante: 250,
    minBuyIn: 5000,
    maxBuyIn: 25000,
    minBalance: 5000,
  ),
];
