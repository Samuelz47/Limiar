import 'package:flutter/painting.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/features/table/layout/opponent_seat.dart'
    show SeatMetrics;
import 'package:limiar/features/table/layout/table_geometry.dart';

void main() {
  group('posições dos oponentes (docs/05 §4)', () {
    test('mesa de 4: lateral esquerda, topo centro, lateral direita', () {
      expect(TableGeometry.slotsFor(3), <int>[1, 3, 5]);
    });
    test('mesa de 5: O1, O2, O4, O5', () {
      expect(TableGeometry.slotsFor(4), <int>[1, 2, 4, 5]);
    });
    test('mesa de 6: as 5', () {
      expect(TableGeometry.slotsFor(5), <int>[1, 2, 3, 4, 5]);
    });

    test('assentos giram: horário a partir do jogador local', () {
      final p = TableGeometry.placements(
        yourSeat: 3,
        occupied: <bool>[true, true, true, true, false, false],
      );
      expect(p.map((e) => (e.seat, e.slot)), <(int, int)>[
        (0, 1),
        (1, 3),
        (2, 5),
      ]);
    });

    test(
      'assento vazio no meio não deixa buraco: a ordem horária se mantém',
      () {
        final p = TableGeometry.placements(
          yourSeat: 1,
          occupied: <bool>[true, true, false, true, true, true],
        );
        // oponentes: 3, 4, 5, 0 (o 2 está vazio) -> mesa de 5
        expect(p.map((e) => (e.seat, e.slot)), <(int, int)>[
          (3, 1),
          (4, 2),
          (5, 4),
          (0, 5),
        ]);
      },
    );

    test('mesa de 6 com o jogador local no assento 5', () {
      final p = TableGeometry.placements(
        yourSeat: 5,
        occupied: List<bool>.filled(6, true),
      );
      expect(p.map((e) => e.seat), <int>[0, 1, 2, 3, 4]);
      expect(p.map((e) => e.slot), <int>[1, 2, 3, 4, 5]);
    });

    test('esperando jogadores (menos de 4): posições simétricas', () {
      expect(TableGeometry.slotsFor(0), isEmpty);
      expect(TableGeometry.slotsFor(1), <int>[3]);
      expect(TableGeometry.slotsFor(2), <int>[2, 4]);
    });

    test('três colunas: nenhum assento encosta em outro', () {
      const grid = PixelGridData(artScale: 4, devicePixelRatio: 2);
      const region = Rect.fromLTRB(0, 72, 360, 330);
      final rects = <Rect>[
        for (var s = 1; s <= 5; s++)
          TableGeometry.slotRect(
            slot: s,
            opponents: region,
            grid: grid,
            seatHeight: 106,
            screenHeight: 640,
          ),
      ];
      for (var i = 0; i < 5; i++) {
        for (var j = i + 1; j < 5; j++) {
          expect(rects[i].overlaps(rects[j]), isFalse, reason: '$i/$j');
        }
        expect(rects[i].top, greaterThanOrEqualTo(region.top));
        expect(rects[i].bottom, lessThanOrEqualTo(region.bottom + 1e-6));
      }
      // o topo é o mais alto, depois os cantos e as laterais; os lados são simétricos
      expect(rects[2].top, lessThan(rects[1].top));
      expect(rects[1].top, lessThan(rects[0].top));
      expect(rects[4].top, rects[0].top);
      expect(rects[3].top, rects[1].top);
    });
  });

  group('regiões e zona do polegar', () {
    const screens = <(Size, double, EdgeInsets)>[
      (Size(360, 640), 2, EdgeInsets.only(top: 24)),
      (Size(360, 640), 3, EdgeInsets.only(top: 24)),
      (Size(360, 780), 3, EdgeInsets.only(top: 24, bottom: 16)),
      (Size(430, 932), 3, EdgeInsets.only(top: 47, bottom: 34)),
      (Size(412, 915), 2.625, EdgeInsets.only(top: 32, bottom: 24)),
    ];
    for (final (size, dpr, safe) in screens) {
      test(
        '$size @${dpr}x: regiões empilhadas e zona do polegar nos 35% de baixo',
        () {
          final grid = PixelGridData.fromPhysicalWidth(size.width * dpr, dpr);
          final r = TableGeometry.regions(
            size: size,
            padding: safe,
            grid: grid,
          );
          // empilhadas, sem buraco nem sobreposição, dentro da área útil
          expect(r.topBar.top, r.usable.top);
          expect(r.opponents.top, closeTo(r.topBar.bottom, 1e-6));
          // o centro divide a altura com as laterais do arco
          expect(r.center.top, greaterThanOrEqualTo(r.topBar.bottom));
          expect(r.center.top, lessThan(r.opponents.bottom));
          expect(r.opponents.bottom, lessThan(r.center.bottom));
          expect(r.hand.top, closeTo(r.center.bottom, 1e-6));
          expect(r.actions.top, closeTo(r.hand.bottom, 1e-6));
          expect(r.actions.bottom, closeTo(r.usable.bottom, 1e-6));
          // zona do polegar: começa nos 35% inferiores da altura útil e da tela
          expect(r.actions.top, greaterThanOrEqualTo(r.thumbZoneTop - 1e-6));
          expect(
            r.actions.top,
            greaterThanOrEqualTo(size.height * 0.65 - 1e-6),
          );
          // alvo de toque da barra superior
          expect(r.topBar.height, greaterThanOrEqualTo(48 - 1e-6));
        },
      );
    }

    test('tela alta: as faixas se ancoram no cenário', () {
      const size = Size(430, 1200);
      final grid = PixelGridData.fromPhysicalWidth(430 * 3, 3);
      final r = TableGeometry.regions(
        size: size,
        padding: EdgeInsets.zero,
        grid: grid,
      );
      expect(r.opponents.bottom / 1200, closeTo(0.516, 0.001));
      expect(r.hand.top / 1200, closeTo(0.585, 0.001));
      expect(r.actions.height / 1200, closeTo(0.16, 0.001));
    });
  });

  test('avatar com anel, nome e stack cabem no assento', () {
    expect(SeatMetrics.textLeftAp + 30, lessThan(TableGeometry.seatWidthAp));
  });
}
