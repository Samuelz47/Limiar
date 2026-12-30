/// Geometria da mesa (`docs/05` §4): regiões verticais e posições dos oponentes. Pura: só números,
/// sem widget e sem estado de jogo (`AGENTS.md` §4, regra 1).
library;

import 'dart:math' as math;
import 'dart:ui' show Rect, Size;

import 'package:flutter/painting.dart' show EdgeInsets;

import '../../../core/pixel/pixel_grid.dart';

/// Alturas de referência, como fração da **tela inteira**: o cenário a preenche (mesa e círculo do
/// limite são desenhados nele), então a interface se ancora na mesma medida.
abstract final class TableFractions {
  /// Centro do círculo do limite.
  static const double limitCenter = 0.436;

  /// Topo da faixa do pote e do baralho, logo abaixo do círculo.
  static const double pot = 0.516;

  /// Topo da faixa da mão.
  static const double hand = 0.585;

  /// Topo dos assentos: centro, cantos de cima e laterais.
  static const double topSeat = 0.135;
  static const double upperSeats = 0.19;
  static const double sideSeats = 0.345;

  /// Tira do turno + botões, da altura útil.
  static const double actions = 0.16;

  /// A zona do polegar (`AGENTS.md` §2.4): botões só nos 35% inferiores.
  static const double thumbZone = 0.35;
}

/// Alturas mínimas das regiões, em ap (e em dp, para a barra, que tem alvo de toque).
abstract final class TableMinimums {
  /// Barra superior: alvo de toque de 48 dp (`docs/05` §2.4).
  static const double topBarDp = 48;

  /// Do centro do círculo até o topo do texto do limite.
  static const double limitHalfAp = 17;

  /// Leque (elevação 6, carta 40, marcador 7, legenda 9) + linha do jogador (10) e respiro.
  static const double handAp = 74;

  /// Tira do turno + barra de ações.
  static const double actionsAp = 60;
}

/// Regiões da mesa em coordenadas da tela (dp).
final class TableRegions {
  const TableRegions({
    required this.screen,
    required this.usable,
    required this.topBar,
    required this.opponents,
    required this.center,
    required this.hand,
    required this.actions,
  });

  /// Tela inteira.
  final Rect screen;

  /// Área útil: a tela menos a safe area.
  final Rect usable;
  final Rect topBar;

  /// Da barra até a faixa do pote: os assentos cercam o círculo do limite.
  final Rect opponents;

  /// Círculo do limite, pote e baralho (as laterais do alto são dos assentos 1 e 5).
  final Rect center;
  final Rect hand;

  /// Zona do polegar: tira do turno + barra de ações.
  final Rect actions;

  /// Início (em dp, da tela) dos 35% inferiores da área útil.
  double get thumbZoneTop =>
      usable.bottom - usable.height * TableFractions.thumbZone;
}

/// Uma posição de oponente no arco (`docs/05` §4, tabela de posições).
///
/// Posição 1 = lateral esquerda, 2 = topo esquerda, 3 = topo centro, 4 = topo direita,
/// 5 = lateral direita (sentido horário a partir do jogador local, que fica embaixo).
final class OpponentPlacement {
  const OpponentPlacement({required this.seat, required this.slot});

  /// Assento do servidor (0..5).
  final int seat;

  /// Posição no arco (1..5).
  final int slot;

  @override
  bool operator ==(Object other) =>
      other is OpponentPlacement && other.seat == seat && other.slot == slot;

  @override
  int get hashCode => Object.hash(seat, slot);

  @override
  String toString() => 'OpponentPlacement(seat: $seat, slot: $slot)';
}

abstract final class TableGeometry {
  /// Quantas posições o arco tem.
  static const int slotCount = 5;

  /// Largura de um assento de oponente em ap: três colunas em 180 ap, com vão.
  static const int seatWidthAp = 56;

  /// Vão vertical mínimo entre dois assentos da mesma coluna.
  static const int seatGapAp = 2;

  /// Posições usadas por [opponents] oponentes (`docs/05` §4):
  /// 3 → 1, 3, 5 (mesa de 4); 4 → 1, 2, 4, 5 (mesa de 5); 5 → todas (mesa de 6).
  ///
  /// Abaixo de 3 oponentes não há mão (mínimo 4 jogadores, `docs/01` §3): a mesa está esperando
  /// e o `05` não define a posição; usamos 1 → topo centro e 2 → topo esquerda e direita.
  static List<int> slotsFor(int opponents) => switch (opponents) {
    <= 0 => const <int>[],
    1 => const <int>[3],
    2 => const <int>[2, 4],
    3 => const <int>[1, 3, 5],
    4 => const <int>[1, 2, 4, 5],
    _ => const <int>[1, 2, 3, 4, 5],
  };

  /// Oponentes em ordem horária a partir de [yourSeat] (os assentos giram para o jogador local
  /// ficar embaixo). [occupied] diz, para cada assento 0..5, se há alguém sentado.
  static List<OpponentPlacement> placements({
    required int yourSeat,
    required List<bool> occupied,
  }) {
    final n = occupied.length;
    final seats = <int>[
      for (var k = 1; k < n; k++)
        if (occupied[(yourSeat + k) % n]) (yourSeat + k) % n,
    ];
    final slots = slotsFor(seats.length);
    return <OpponentPlacement>[
      for (var i = 0; i < seats.length; i++)
        OpponentPlacement(seat: seats[i], slot: slots[i]),
    ];
  }

  /// Regiões de [size] (menos [padding], a safe area) na grade [grid].
  static TableRegions regions({
    required Size size,
    required EdgeInsets padding,
    required PixelGridData grid,
  }) {
    final screen = Rect.fromLTWH(0, 0, size.width, size.height);
    final usable = Rect.fromLTRB(
      padding.left,
      padding.top,
      size.width - padding.right,
      size.height - padding.bottom,
    );
    final h = usable.height;
    var bar = TableMinimums.topBarDp;
    var actions = math.min(
      math.max(h * TableFractions.actions, grid.toDp(TableMinimums.actionsAp)),
      h * TableFractions.thumbZone,
    );
    var hand = grid.toDp(TableMinimums.handAp);
    // Tela curtíssima: barra, mão e ações ficam com no máximo 3/4 da altura (o conteúdo encolhe
    // com `FittedBox`).
    final total = bar + hand + actions;
    if (total > h * 0.75) {
      final k = h * 0.75 / total;
      bar *= k;
      hand *= k;
      actions *= k;
    }
    final barBottom = usable.top + bar;
    final actionsTop = usable.bottom - actions;
    final handTop = math.min(
      size.height * TableFractions.hand,
      actionsTop - hand,
    );
    final potTop = math.max(
      barBottom,
      math.min(size.height * TableFractions.pot, handTop - grid.toDp(12)),
    );
    final centerTop = math.max(
      barBottom,
      math.min(
        size.height * TableFractions.limitCenter -
            grid.toDp(TableMinimums.limitHalfAp),
        potTop - grid.toDp(2 * TableMinimums.limitHalfAp),
      ),
    );
    Rect band(double top, double bottom) =>
        Rect.fromLTRB(usable.left, top, usable.right, bottom);

    return TableRegions(
      screen: screen,
      usable: usable,
      topBar: band(usable.top, barBottom),
      opponents: band(barBottom, potTop),
      center: band(centerTop, handTop),
      hand: band(handTop, actionsTop),
      actions: band(actionsTop, usable.bottom),
    );
  }

  /// Retângulo do assento na posição [slot] (1..5) dentro de [opponents], em três colunas: 1 e 2 à
  /// esquerda (lateral e canto), 3 no topo, 4 e 5 à direita. [screenHeight] ancora as alturas no
  /// cenário; se dois assentos não couberem na coluna, cada um fica com metade dela.
  static Rect slotRect({
    required int slot,
    required Rect opponents,
    required PixelGridData grid,
    required double seatHeight,
    required double screenHeight,
  }) {
    assert(slot >= 1 && slot <= slotCount);
    final gap = grid.toDp(seatGapAp);
    final cell = opponents.width / 3;
    final width = math.min(grid.toDp(seatWidthAp), cell);
    final height = math.min(seatHeight, (opponents.height - 2 * gap) / 2);
    final sideTop = math.min(
      screenHeight * TableFractions.sideSeats,
      opponents.bottom - height,
    );
    final upperTop = math.min(
      screenHeight * TableFractions.upperSeats,
      sideTop - gap - height,
    );
    final top = switch (slot) {
      1 || 5 => sideTop,
      2 || 4 => upperTop,
      _ => math.min(screenHeight * TableFractions.topSeat, upperTop),
    };
    final column = switch (slot) {
      1 || 2 => 0,
      3 => 1,
      _ => 2,
    };
    return Rect.fromLTWH(
      opponents.left + cell * column + (cell - width) / 2,
      math.max(top, opponents.top + gap / 2),
      width,
      height,
    );
  }
}
