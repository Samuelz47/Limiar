/// Avisos centrais da mesa (D-305, `docs/05` §4.4):
/// - [HandOutcomeBanner]: desfecho da mão em `Payout` (~70% da largura), com cor por resultado
///   (Vitória verde, Derrota coral, Empate azul, desistência neutra), valor líquido com sinal
///   copiado de `results` e contagem regressiva até `ending.nextHandAt` pelo relógio do servidor.
/// - [PhaseAnnouncementBanner]: anúncio breve e não bloqueante de troca de fase (`Apostas 1`,
///   `Compras`, `Apostas 2`), com o algarismo da rodada em destaque sobre dourado.
///
/// Regra de ouro 1 (`AGENTS.md` §4): o cliente NUNCA calcula resultado nem valor líquido. Sem
/// `results` do servidor, [HandOutcomeBanner] não aparece.
library;

import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../state/table_state.dart';
import '../state/table_store.dart';
import '../widgets/clareira.dart';

/// Chaves para testes (MOB-15 e capturas visuais).
abstract final class HandBannerKeys {
  static const Key outcome = Key('hand-outcome-banner');
  static const Key outcomeTitle = Key('hand-outcome-title');
  static const Key outcomeDetail = Key('hand-outcome-detail');
  static const Key outcomeNet = Key('hand-outcome-net');
  static const Key outcomeCountdown = Key('hand-outcome-countdown');
  static const Key phaseBanner = Key('phase-announcement');
  static const Key bettingRoundBadge = Key('betting-round-badge');
}

/// Duração da janela de contagem e de pagamento (`docs/03` §2.2, D-305: 3 s cada).
const Duration kEndingWindow = Duration(seconds: 3);

/// Duração do anúncio breve de troca de fase.
const Duration kPhaseAnnouncementDuration = Duration(milliseconds: 1400);

/// Paleta de cada desfecho (prévia 3 aprovada, `clareira-v3`).
@immutable
final class OutcomePalette {
  const OutcomePalette({
    required this.tint,
    required this.edge,
    required this.fill,
    required this.deep,
    required this.title,
  });

  final Color tint;
  final Color edge;
  final Color fill;
  final Color deep;
  final String title;

  static const OutcomePalette win = OutcomePalette(
    tint: Color(0xFF9DFFC0),
    edge: Color(0xFF53C98A),
    fill: Color(0xFF104332),
    deep: Color(0xFF042C21),
    title: 'VITÓRIA',
  );

  static const OutcomePalette loss = OutcomePalette(
    tint: Color(0xFFFFAEA3),
    edge: Color(0xFFEF867D),
    fill: Color(0xFF592C32),
    deep: Color(0xFF361D26),
    title: 'DERROTA',
  );

  static const OutcomePalette split = OutcomePalette(
    tint: Color(0xFFA7DCFF),
    edge: Color(0xFF73B5F9),
    fill: Color(0xFF1D4261),
    deep: Color(0xFF102A46),
    title: 'EMPATE',
  );

  static const OutcomePalette fold = OutcomePalette(
    tint: Color(0xFFECE7C7),
    edge: Color(0xFFAC9D79),
    fill: Color(0xFF11322C),
    deep: Color(0xFF0C221F),
    title: 'DESISTÊNCIA',
  );

  static OutcomePalette forOutcome(String outcome) => switch (outcome) {
    'Win' => win,
    'Loss' => loss,
    'Split' => split,
    _ => fold,
  };
}

/// Aviso central compacto (~70% da largura) no pagamento (`Payout`), sem cobrir limite nem cartas.
class HandOutcomeBanner extends ConsumerWidget {
  const HandOutcomeBanner({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final result = ref.watch(localHandResultProvider);
    if (result == null) return const SizedBox.shrink();
    final byForfeit = ref.watch(
      awardsProvider.select((a) => a?.byForfeit ?? false),
    );
    final detail = ref.watch(
      tableStoreProvider.select((s) => _detailFor(s, result, byForfeit)),
    );
    final palette = OutcomePalette.forOutcome(result.outcome);
    final grid = PixelGrid.of(context);
    final netFormatted = formatChips(result.net, signed: true);

    return IgnorePointer(
      child: LayoutBuilder(
        builder: (context, box) {
          final targetWidth = box.maxWidth * 0.70;
          return Center(
            child: SizedBox(
              width: targetWidth,
              child: FittedBox(
                fit: BoxFit.scaleDown,
                child: SizedBox(
                  width: targetWidth,
                  child: Semantics(
                    container: true,
                    liveRegion: true,
                    label: '${palette.title}, $netFormatted fichas, $detail',
                    excludeSemantics: true,
                    child: CustomPaint(
                      key: HandBannerKeys.outcome,
                      painter: _BeveledBannerPainter(
                        apDp: grid.ap,
                        tint: palette.tint,
                        edge: palette.edge,
                        fill: palette.fill,
                        deep: palette.deep,
                      ),
                      child: Padding(
                        padding: EdgeInsets.symmetric(
                          horizontal: grid.toDp(Spacing.s3),
                          vertical: grid.toDp(Spacing.s1),
                        ),
                        child: Column(
                          mainAxisSize: MainAxisSize.min,
                          children: <Widget>[
                            FittedBox(
                              fit: BoxFit.scaleDown,
                              child: Row(
                                mainAxisSize: MainAxisSize.min,
                                mainAxisAlignment: MainAxisAlignment.center,
                                crossAxisAlignment: CrossAxisAlignment.center,
                                children: <Widget>[
                                  Text(
                                    palette.title,
                                    key: HandBannerKeys.outcomeTitle,
                                    maxLines: 1,
                                    style: Clareira.text(
                                      16,
                                      weight: 700,
                                      color: palette.tint,
                                      onScene: false,
                                    ).copyWith(letterSpacing: 0.8),
                                  ),
                                  SizedBox(width: grid.toDp(Spacing.s3)),
                                  const ClareiraIcon('ficha', sizeAp: 8),
                                  SizedBox(width: grid.toDp(1)),
                                  PixelDigits.chips(
                                    result.net,
                                    key: HandBannerKeys.outcomeNet,
                                    signed: true,
                                    scale: 2,
                                    color: const Color(0xFFFFF7DE),
                                    shadowColor: LimiarColors.ink900,
                                  ),
                                  SizedBox(width: grid.toDp(1)),
                                  Text(
                                    'fichas',
                                    style: Clareira.text(
                                      12,
                                      weight: 600,
                                      color: const Color(0xFFFFF7DE),
                                      onScene: false,
                                    ),
                                  ),
                                ],
                              ),
                            ),
                            SizedBox(height: grid.toDp(1)),
                            Text(
                              detail,
                              key: HandBannerKeys.outcomeDetail,
                              maxLines: 1,
                              overflow: TextOverflow.ellipsis,
                              textAlign: TextAlign.center,
                              style: Clareira.text(
                                12,
                                weight: 500,
                                color: const Color(0xFFF4F8F1),
                                onScene: false,
                              ),
                            ),
                          ],
                        ),
                      ),
                    ),
                  ),
                ),
              ),
            ),
          );
        },
      ),
    );
  }

  static String _detailFor(
    TableState? s,
    HandResultDto local,
    bool byForfeit,
  ) {
    switch (local.outcome) {
      case 'Win':
        return byForfeit ? 'Os demais desistiram' : 'Você levou o pote';
      case 'Split':
        return 'Pote dividido';
      case 'Fold':
        return 'Você saiu da mão';
      default:
        final results = s?.view.results;
        if (s != null && results != null) {
          final winners = results.where((r) => r.outcome == 'Win').toList();
          if (winners.length == 1) {
            final name = s.seat(winners.single.seat)?.displayName;
            if (name != null && name.isNotEmpty) return '$name levou o pote';
          }
        }
        return 'Outro jogador levou';
    }
  }
}

/// Anúncio breve e não bloqueante de troca de fase (`Apostas 1`, `Compras`, `Apostas 2`).
/// Nunca intercepta toques (`IgnorePointer`), limpa em `TableSnapshot` e, enquanto ativo,
/// substitui [fallback] (ex.: `PotsRow`) para nada vazar por trás do aviso.
class PhaseAnnouncementBanner extends ConsumerStatefulWidget {
  const PhaseAnnouncementBanner({super.key, this.fallback});

  final Widget? fallback;

  @override
  ConsumerState<PhaseAnnouncementBanner> createState() =>
      _PhaseAnnouncementBannerState();
}

@immutable
final class _PhaseNotice {
  const _PhaseNotice(this.label, {this.round});

  final String label;
  final int? round;
}

class _PhaseAnnouncementBannerState
    extends ConsumerState<PhaseAnnouncementBanner> {
  _PhaseNotice? _notice;
  Timer? _hide;

  @override
  void initState() {
    super.initState();
    ref.listenManual<TableState?>(tableStoreProvider, _onState);
  }

  @override
  void dispose() {
    _hide?.cancel();
    super.dispose();
  }

  void _onState(TableState? before, TableState? after) {
    if (after == null) {
      _clear();
      return;
    }
    final e = after.lastEvent;
    if (e == null || identical(e, before?.lastEvent)) return;
    final p = e.payload;
    if (p is TableSnapshotPayload ||
        p is HandStartedPayload ||
        p is ShowdownRevealedPayload ||
        p is PotsAwardedPayload) {
      _clear();
      return;
    }
    final _PhaseNotice? next = switch (p) {
      CardsRevealedPayload() => const _PhaseNotice('Apostas', round: 1),
      BettingRoundEndedPayload(round: 1) => const _PhaseNotice('Compras'),
      HitPhaseEndedPayload() => const _PhaseNotice('Apostas', round: 2),
      _ => null,
    };
    if (next == null) return;
    _hide?.cancel();
    setState(() => _notice = next);
    _hide = Timer(kPhaseAnnouncementDuration, _clear);
  }

  void _clear() {
    _hide?.cancel();
    _hide = null;
    if (_notice != null && mounted) setState(() => _notice = null);
  }

  @override
  Widget build(BuildContext context) {
    final notice = _notice;
    if (notice == null) return widget.fallback ?? const SizedBox.shrink();
    final grid = PixelGrid.of(context);
    final round = notice.round;
    return IgnorePointer(
      child: Center(
        child: FittedBox(
          fit: BoxFit.scaleDown,
          child: Semantics(
            liveRegion: true,
            label: round == null ? notice.label : '${notice.label} $round',
            excludeSemantics: true,
            child: CustomPaint(
              key: HandBannerKeys.phaseBanner,
              painter: _BeveledBannerPainter(
                apDp: grid.ap,
                tint: OutcomePalette.fold.tint,
                edge: OutcomePalette.fold.edge,
                fill: OutcomePalette.fold.fill,
                deep: OutcomePalette.fold.deep,
              ),
              child: Padding(
                padding: EdgeInsets.symmetric(
                  horizontal: grid.toDp(Spacing.s4),
                  vertical: grid.toDp(Spacing.s2),
                ),
                child: Row(
                  mainAxisSize: MainAxisSize.min,
                  children: <Widget>[
                    Text(
                      notice.label,
                      maxLines: 1,
                      style: Clareira.text(
                        18,
                        weight: 700,
                        color: const Color(0xFFFFF7DE),
                        onScene: false,
                      ),
                    ),
                    if (round != null) ...<Widget>[
                      SizedBox(width: grid.toDp(Spacing.s2)),
                      BettingRoundBadge(round: round),
                    ],
                  ],
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}

/// Algarismo da rodada (`1` ou `2`) em destaque sobre dourado (prévia 3, `clareira-v3`).
class BettingRoundBadge extends StatelessWidget {
  const BettingRoundBadge({super.key, required this.round});

  final int round;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    return ClipRRect(
      key: HandBannerKeys.bettingRoundBadge,
      borderRadius: BorderRadius.circular(grid.toDp(1)),
      child: Container(
        padding: EdgeInsets.symmetric(
          horizontal: grid.toDp(2),
          vertical: grid.toDp(1),
        ),
        decoration: BoxDecoration(
          color: const Color(0xFFFFDD87),
          border: Border(
            top: BorderSide(color: const Color(0xFFFFEFB6), width: grid.ap),
            bottom: BorderSide(color: const Color(0xFF936633), width: grid.ap),
          ),
        ),
        child: PixelDigits(
          '$round',
          scale: 2,
          color: const Color(0xFF202918),
        ),
      ),
    );
  }
}

/// Moldura pixelada chanfrada (cantos em degrau como o `#hero` da prévia 3).
class _BeveledBannerPainter extends CustomPainter {
  const _BeveledBannerPainter({
    required this.apDp,
    required this.tint,
    required this.edge,
    required this.fill,
    required this.deep,
  });

  final double apDp;
  final Color tint;
  final Color edge;
  final Color fill;
  final Color deep;

  Path _steppedPath(Rect r, double step) {
    final s = step;
    final s2 = step * 2;
    return Path()
      ..moveTo(r.left, r.top + s2)
      ..lineTo(r.left + s, r.top + s2)
      ..lineTo(r.left + s, r.top + s)
      ..lineTo(r.left + s2, r.top + s)
      ..lineTo(r.left + s2, r.top)
      ..lineTo(r.right - s2, r.top)
      ..lineTo(r.right - s2, r.top + s)
      ..lineTo(r.right - s, r.top + s)
      ..lineTo(r.right - s, r.top + s2)
      ..lineTo(r.right, r.top + s2)
      ..lineTo(r.right, r.bottom - s2)
      ..lineTo(r.right - s, r.bottom - s2)
      ..lineTo(r.right - s, r.bottom - s)
      ..lineTo(r.right - s2, r.bottom - s)
      ..lineTo(r.right - s2, r.bottom)
      ..lineTo(r.left + s2, r.bottom)
      ..lineTo(r.left + s2, r.bottom - s)
      ..lineTo(r.left + s, r.bottom - s)
      ..lineTo(r.left + s, r.bottom - s2)
      ..lineTo(r.left, r.bottom - s2)
      ..close();
  }

  @override
  void paint(Canvas canvas, Size size) {
    final outer = Offset.zero & size;
    final step = apDp * 2;
    // Sombra dura embaixo
    canvas.drawPath(
      _steppedPath(outer.shift(Offset(0, apDp)), step),
      Paint()
        ..color = const Color(0xB0021611)
        ..isAntiAlias = false,
    );
    // Borda em degradê
    canvas.drawPath(
      _steppedPath(outer, step),
      Paint()
        ..isAntiAlias = false
        ..shader = LinearGradient(
          begin: Alignment.topLeft,
          end: Alignment.bottomRight,
          colors: <Color>[tint, edge],
        ).createShader(outer),
    );
    // Miolo em degradê
    final inner = outer.deflate(apDp);
    if (inner.isEmpty) return;
    canvas.drawPath(
      _steppedPath(inner, step),
      Paint()
        ..isAntiAlias = false
        ..shader = LinearGradient(
          begin: Alignment.topCenter,
          end: Alignment.bottomCenter,
          colors: <Color>[fill, deep],
        ).createShader(inner),
    );
  }

  @override
  bool shouldRepaint(_BeveledBannerPainter old) =>
      old.apDp != apDp ||
      old.tint != tint ||
      old.edge != edge ||
      old.fill != fill ||
      old.deep != deep;
}
