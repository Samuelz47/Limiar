/// Geometria da mesa (`docs/05` §4): regiões verticais e posições dos oponentes. Pura: só números,
/// sem widget e sem estado de jogo (`AGENTS.md` §4, regra 1).
library;

import 'dart:math' as math;
import 'dart:ui' show Rect, Size;

import 'package:flutter/painting.dart' show EdgeInsets;

import '../../../core/pixel/pixel_grid.dart';

/// Percentuais da altura útil (descontada a safe area) de `docs/05` §4.
abstract final class TableFractions {
  static const double topBar = 0.06;
  static const double opponents = 0.28;
  static const double center = 0.18;
  static const double hand = 0.22;
  static const double actions = 0.26;

  /// A zona do polegar (`AGENTS.md` §2.4): botões só nos 35% inferiores.
  static const double thumbZone = 0.35;
}

/// Alturas mínimas das regiões, em ap (e em dp, para a barra, que tem alvo de toque).
///
/// Em tela curta (360×640) o percentual sozinho não comporta o conteúdo de tamanho fixo (carta
/// de 40 ap, placa do limite, avatar de 32 ap): a região ganha o mínimo e a zona de ações
/// absorve a diferença, nunca saindo dos 35% inferiores.
abstract final class TableMinimums {
  /// Barra superior: alvo de toque de 48 dp (`docs/05` §2.4).
  static const double topBarDp = 48;

  /// Assento de oponente (70 ap) mais o desnível do arco.
  static const double opponentsAp = 80;

  /// Placa do limite (48 ap) mais a linha de potes (14 ap).
  static const double centerAp = 62;

  /// Cartas (40 ap) + elevação da selecionada (6 ap) + marcador (8 ap) + legenda dos grupos
  /// (`docs/05` §4.4: `NA MÃO` / `À MOSTRA`, 8 ap).
  static const double handAp = 66;

  /// Tira do turno + barra de ações (M3-T8).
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
  final Rect opponents;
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

  /// Largura de um assento de oponente em ap (avatar 32 ap + anel de 1 ap de cada lado).
  static const int seatWidthAp = 34;

  /// Desnível do arco em ap por posição (laterais mais baixas que o topo).
  static const List<double> arcDropAp = <double>[10, 3, 0, 3, 10];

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

    var bar = math.max(h * TableFractions.topBar, TableMinimums.topBarDp);
    var opp = math.max(
      h * TableFractions.opponents,
      grid.toDp(TableMinimums.opponentsAp),
    );
    var center = math.max(
      h * TableFractions.center,
      grid.toDp(TableMinimums.centerAp),
    );
    var hand =
        math.max(h * TableFractions.hand, grid.toDp(TableMinimums.handAp));
    // A zona do polegar fica com o que sobra, até o teto de 35%.
    var actions = math.max(
      h - bar - opp - center - hand,
      grid.toDp(TableMinimums.actionsAp),
    );
    actions = math.min(actions, h * TableFractions.thumbZone);

    // Tela curtíssima: os mínimos não cabem. Encolhe tudo na mesma proporção (o conteúdo de cada
    // região se ajusta com FittedBox em vez de estourar).
    final total = bar + opp + center + hand + actions;
    if (total > h) {
      final k = h / total;
      bar *= k;
      opp *= k;
      center *= k;
      hand *= k;
      actions *= k;
    } else {
      // Sobrou altura (zona de ações no teto): devolve ao arco e ao centro.
      final extra = h - total;
      opp += extra / 2;
      center += extra / 2;
    }

    var y = usable.top;
    Rect band(double height) {
      final r = Rect.fromLTWH(usable.left, y, usable.width, height);
      y += height;
      return r;
    }

    return TableRegions(
      screen: screen,
      usable: usable,
      topBar: band(bar),
      opponents: band(opp),
      center: band(center),
      hand: band(hand),
      actions: Rect.fromLTRB(
        usable.left,
        usable.bottom - actions,
        usable.right,
        usable.bottom,
      ),
    );
  }

  /// Retângulo do assento na posição [slot] (1..5) dentro de [opponents]: a largura é dividida em
  /// 5 colunas iguais (um assento por coluna, sem sobreposição horizontal), o desnível do arco
  /// desce as laterais. [seatHeight] limita o desnível ao que cabe na região.
  static Rect slotRect({
    required int slot,
    required Rect opponents,
    required PixelGridData grid,
    required double seatHeight,
  }) {
    assert(slot >= 1 && slot <= slotCount);
    final cell = opponents.width / slotCount;
    final width = math.min(grid.toDp(seatWidthAp), cell);
    final room = math.max(0.0, opponents.height - seatHeight);
    final drop = math.min(grid.toDp(arcDropAp[slot - 1]), room);
    final left = opponents.left + cell * (slot - 1) + (cell - width) / 2;
    final height = math.min(seatHeight, opponents.height - drop);
    return Rect.fromLTWH(left, opponents.top + drop, width, height);
  }
}
