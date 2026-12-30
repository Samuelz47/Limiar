/// Tela de Recompensas (`docs/05` §3.3 e §4.2, M4-T6, D-061): a lua do dia sobre o lago, os 7 dias
/// da sequência, `Resgatar`, os vídeos do dia e a contagem até `nextResetUtc`.
///
/// Só mostra o que o servidor devolveu. Os estados do tile (resgatado, hoje, futuro) são
/// **leitura** de `streakDay` e `claimedToday`: nenhum valor, dia ou saldo é calculado aqui.
library;

import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../../core/scenery.dart';
import '../shop/clareira_kit.dart';
import '../table/fx/pop_digits.dart';
import 'rewards_api.dart';
import 'rewards_controller.dart';

/// Quantos dias tem a sequência (`docs/02` §3.2); são os 7 sprites de `rewards/`.
const int kStreakDays = 7;

enum DayState { claimed, available, future }

/// Estado do tile do [day] (1…7) a partir do que o servidor disse: `streakDay` é o dia do
/// resgate de hoje se `claimedToday`, senão o dia que o próximo resgate vale (`docs/03` D-055).
DayState dayStateFor(int day, DailyLoginStatus d) {
  if (d.claimedToday) {
    return day <= d.streakDay ? DayState.claimed : DayState.future;
  }
  if (day < d.streakDay) return DayState.claimed;
  return day == d.streakDay ? DayState.available : DayState.future;
}

/// `HH:MM:SS` de [d], arredondando os segundos para cima (o relógio nunca mostra 00:00:00 antes
/// da hora).
String formatCountdown(Duration d) {
  final total = (d.inMilliseconds + 999) ~/ 1000;
  String two(int v) => v.toString().padLeft(2, '0');
  return '${two(total ~/ 3600)}:${two(total % 3600 ~/ 60)}:${two(total % 60)}';
}

class RewardsScreen extends StatefulWidget {
  const RewardsScreen({super.key, required this.controller, this.onBack});

  final RewardsController controller;
  final VoidCallback? onBack;

  @override
  State<RewardsScreen> createState() => _RewardsScreenState();
}

class _RewardsScreenState extends State<RewardsScreen>
    with SingleTickerProviderStateMixin {
  late final AnimationController _coins = AnimationController(
    vsync: this,
    duration: const Duration(milliseconds: 950),
  );
  int? _balance;
  VideoPhase _video = VideoPhase.idle;

  /// De onde as fichas saem: do resgate ou do vídeo, em fração da altura.
  double _coinsFrom = 0.66;

  RewardsController get _c => widget.controller;

  @override
  void initState() {
    super.initState();
    _balance = _c.balance;
    _c.addListener(_onChange);
    unawaited(_c.load());
  }

  /// O voo das fichas só enfeita um crédito que o **servidor** já confirmou.
  void _onChange() {
    final before = _balance;
    final now = _c.balance;
    _balance = now;
    final fromVideo = _video == VideoPhase.confirming;
    _video = _c.video;
    if (!mounted || before == null || now == null || now <= before) return;
    if (MediaQuery.maybeDisableAnimationsOf(context) ?? false) return;
    _coinsFrom = fromVideo ? 0.82 : 0.66;
    unawaited(_coins.forward(from: 0));
  }

  @override
  void dispose() {
    _c.removeListener(_onChange);
    _coins.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => ColoredBox(
    color: Clareira.night,
    child: ListenableBuilder(
      listenable: _c,
      builder: (context, _) => LayoutBuilder(builder: _body),
    ),
  );

  Widget _body(BuildContext context, BoxConstraints box) {
    final s = _c.status;
    final h = box.maxHeight;
    final pad = MediaQuery.paddingOf(context);
    return Stack(
      fit: StackFit.expand,
      children: <Widget>[
        // o cenário rola junto: só sai do lugar quando o conteúdo não cabe
        SingleChildScrollView(
          child: ConstrainedBox(
            constraints: BoxConstraints(minHeight: h),
            child: Stack(
              children: <Widget>[
                Positioned(
                  top: 0,
                  left: 0,
                  right: 0,
                  height: h * 0.44,
                  child: const Scenery(scene: 'lake'),
                ),
                ContentWidth(
                  child: Padding(
                    padding: EdgeInsets.only(bottom: pad.bottom),
                    child: ConstrainedBox(
                      constraints: BoxConstraints(minHeight: h - pad.bottom),
                      child: s == null
                          ? _placeholder(h)
                          : _content(context, s, h, pad.top),
                    ),
                  ),
                ),
                Positioned(
                  top: math.max(pad.top, h * 0.012),
                  left: 0,
                  right: 0,
                  child: ContentWidth(
                    child: SceneBar(
                      title: 'Recompensas',
                      centered: false,
                      onBack: widget.onBack,
                      balance: s == null ? null : _balanceOf(s),
                    ),
                  ),
                ),
              ],
            ),
          ),
        ),
        IgnorePointer(
          child: AnimatedBuilder(
            animation: _coins,
            builder: (context, _) => _coins.isAnimating
                ? _flight(box.biggest, pad.top)
                : const SizedBox.shrink(),
          ),
        ),
      ],
    );
  }

  Widget _balanceOf(RewardsStatus s) => Semantics(
    label: 'Saldo ${formatChips(s.balance)} fichas',
    liveRegion: true,
    child: ExcludeSemantics(
      child: PopDigits(
        s.balance,
        key: const Key('rewards-balance'),
        scale: 1,
        color: Clareira.cream,
        shadowColor: LimiarColors.ink900,
      ),
    ),
  );

  Widget _placeholder(double h) {
    final failed = _c.phase == RewardsPhase.failed;
    return Padding(
      padding: EdgeInsets.fromLTRB(24, h * 0.5, 24, 24),
      child: Column(
        children: <Widget>[
          Text(
            failed ? (_c.error ?? kRewardsLoadError) : 'Carregando...',
            key: const Key('rewards-placeholder'),
            textAlign: TextAlign.center,
            style: LimiarText.body.copyWith(color: Clareira.cream),
          ),
          if (failed) ...<Widget>[
            const SizedBox(height: 16),
            StoneButton(label: 'Tentar de novo', onTap: _c.load),
          ],
        ],
      ),
    );
  }

  Widget _content(
    BuildContext context,
    RewardsStatus s,
    double h,
    double topPad,
  ) {
    final u = Clareira.unit(context);
    final d = s.dailyLogin;
    final busy = _c.phase == RewardsPhase.claiming;
    final notice = _c.notice;
    final error = _c.error;
    final moonTop = math.max(h * 0.1, topPad + kMinTouchTargetDp);
    final moon = math.min(u * 30, h * 0.315 - moonTop);
    return Column(
      mainAxisAlignment: MainAxisAlignment.spaceBetween,
      children: <Widget>[
        Column(
          children: <Widget>[
            SizedBox(height: moonTop),
            PixelImage(
              'assets/sprites/rewards/moon_day_${d.streakDay.clamp(1, kStreakDays)}.png',
              key: const Key('rewards-orb'),
              width: moon,
              height: moon,
            ),
            SizedBox(height: h * 0.012),
            _Headline(controller: _c),
          ],
        ),
        Padding(
          padding: EdgeInsets.fromLTRB(u * 2, h * 0.02, u * 2, 0),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: <Widget>[
              for (var day = 1; day <= kStreakDays; day++)
                Expanded(
                  child: DayTile(
                    day: day,
                    state: dayStateFor(day, d),
                    amount: !d.claimedToday && day == d.streakDay
                        ? d.nextAmount
                        : null,
                  ),
                ),
            ],
          ),
        ),
        Padding(
          padding: EdgeInsets.fromLTRB(u * 6, h * 0.02, u * 6, h * 0.02),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: <Widget>[
              if (notice != null) ...<Widget>[
                SceneNotice(text: notice, textKey: const Key('rewards-notice')),
                const SizedBox(height: 8),
              ],
              if (error != null) ...<Widget>[
                SceneNotice(
                  text: error,
                  textKey: const Key('rewards-error'),
                  style: PixelPanelStyle.danger,
                ),
                const SizedBox(height: 8),
              ],
              Center(
                child: SizedBox(
                  width: u * 78,
                  child: StoneButton(
                    key: const Key('rewards-claim'),
                    kind: StoneKind.hero,
                    label: d.claimedToday
                        ? 'Resgatado'
                        : 'Resgatar +${formatChips(d.nextAmount)}',
                    onTap: (d.claimedToday || busy) ? null : _c.claim,
                  ),
                ),
              ),
            ],
          ),
        ),
        Padding(
          padding: EdgeInsets.symmetric(horizontal: u * 5.5),
          child: _Videos(controller: _c),
        ),
        Padding(
          padding: EdgeInsets.symmetric(vertical: h * 0.018),
          child: Countdown(controller: _c),
        ),
      ],
    );
  }

  Widget _flight(Size size, double topPad) {
    final u = Clareira.unit(context);
    final column = math.min(size.width, kMaxContentWidthDp);
    final from = Offset(size.width / 2, size.height * _coinsFrom);
    final to = Offset(
      (size.width + column) / 2 - u * 18,
      math.max(topPad, size.height * 0.012) + kMinTouchTargetDp / 2,
    );
    return Stack(
      children: <Widget>[
        for (var i = 0; i < 7; i++)
          Builder(
            builder: (context) {
              // 680 ms de voo, 45 ms entre uma ficha e a outra
              final t = ((_coins.value * 950 - i * 45) / 680).clamp(0.0, 1.0);
              final spread = from + Offset((i - 3) * u * 5, -u * 17);
              final at = t < 0.5
                  ? Offset.lerp(from, spread, t * 2)!
                  : Offset.lerp(spread, to, t * 2 - 1)!;
              return Positioned(
                left: at.dx - u * 2.5,
                top: at.dy - u * 2.5,
                child: Opacity(
                  opacity: t == 1 ? 0 : 1,
                  child: PixelImage(Clareira.coin, width: u * 5),
                ),
              );
            },
          ),
      ],
    );
  }
}

/// "Dia 3 de 7 · Hoje" e o valor que o servidor paga por ele.
class _Headline extends StatelessWidget {
  const _Headline({required this.controller});

  final RewardsController controller;

  @override
  Widget build(BuildContext context) {
    final u = Clareira.unit(context);
    final d = controller.status!.dailyLogin;
    final last = controller.lastClaim;
    // já resgatado, `nextAmount` é o de amanhã: o de hoje só se conhece pelo próprio resgate
    final int? amount = !d.claimedToday
        ? d.nextAmount
        : last != null && last.streakDay == d.streakDay
        ? last.amount
        : null;
    return Column(
      children: <Widget>[
        MixedText(
          'Dia ${d.streakDay} de $kStreakDays · '
          '${d.claimedToday ? 'Resgatado' : 'Hoje'}',
          style: LimiarText.body.copyWith(
            fontSize: u * 4.9,
            color: const Color(0xFFF6DFAA),
            shadows: const <Shadow>[
              Shadow(color: Color(0xFF031510), offset: Offset(0, 2)),
              Shadow(color: Color(0xFF031510), blurRadius: 6),
            ],
          ),
        ),
        const SizedBox(height: 4),
        if (amount == null)
          Text(
            'Volte amanhã',
            style: LimiarText.title.copyWith(color: Clareira.title),
          )
        else
          Semantics(
            label: '${formatChips(amount)} fichas',
            excludeSemantics: true,
            child: Row(
              mainAxisAlignment: MainAxisAlignment.center,
              children: <Widget>[
                PixelImage(Clareira.coin, width: u * 7.5),
                SizedBox(width: u * 2),
                PixelDigits.chips(
                  amount,
                  signed: true,
                  scale: 2,
                  color: const Color(0xFFFFE294),
                  shadowColor: const Color(0xFF362B19),
                ),
              ],
            ),
          ),
      ],
    );
  }
}

/// Um dia da sequência: a lua da fase, o selo se resgatado, o quadro dourado se é hoje e cinza se
/// futuro (o halo do dia 7 continua aceso).
class DayTile extends StatelessWidget {
  const DayTile({
    super.key,
    required this.day,
    required this.state,
    this.amount,
  });

  final int day;
  final DayState state;

  /// Valor que o servidor informou para este dia, ou `null`: o app não deduz os outros.
  final int? amount;

  static const ColorFilter _grey = ColorFilter.matrix(<double>[
    0.2126, 0.7152, 0.0722, 0, 0, //
    0.2126, 0.7152, 0.0722, 0, 0,
    0.2126, 0.7152, 0.0722, 0, 0,
    0, 0, 0, 0.64, 0,
  ]);

  @override
  Widget build(BuildContext context) {
    final u = Clareira.unit(context);
    final today = state == DayState.available;
    final amount = this.amount;
    final color = switch (state) {
      DayState.available => const Color(0xFFFFE19A),
      DayState.claimed => const Color(0xFF86B9A2),
      DayState.future => Clareira.mist,
    };
    final value = amount == null ? '' : ', ${formatChips(amount)} fichas';
    final label = switch (state) {
      DayState.claimed => 'Dia $day, resgatado',
      DayState.available => 'Dia $day, disponível hoje$value',
      DayState.future => 'Dia $day, bloqueado',
    };
    Widget moon = PixelImage(
      'assets/sprites/rewards/moon_day_$day.png',
      key: Key('moon-$day'),
      width: u * 12,
    );
    if (state == DayState.future && day != kStreakDays) {
      moon = ColorFiltered(colorFilter: _grey, child: moon);
    }
    Widget line(String text) => FittedBox(
      fit: BoxFit.scaleDown,
      child: MixedText(
        text,
        maxLines: 1,
        style: LimiarText.body.copyWith(fontSize: u * 4.1, color: color),
      ),
    );
    return Semantics(
      label: label,
      excludeSemantics: true,
      child: Container(
        key: Key('day-$day-${state.name}'),
        padding: EdgeInsets.symmetric(vertical: u * 1.8, horizontal: 1),
        decoration: BoxDecoration(
          gradient: today
              ? const LinearGradient(
                  begin: Alignment.topCenter,
                  end: Alignment.bottomCenter,
                  colors: <Color>[Color(0xFF3B4931), Color(0xFF243725)],
                )
              : null,
          border: Border.all(
            color: today ? const Color(0xFFE7BF72) : const Color(0x00000000),
            width: 2,
          ),
        ),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: <Widget>[
            line(today ? 'Hoje' : 'Dia $day'),
            SizedBox(height: u * 1.4),
            Stack(
              alignment: Alignment.center,
              children: <Widget>[
                moon,
                if (state == DayState.claimed)
                  Positioned(
                    right: 0,
                    bottom: 0,
                    child: PixelImage(
                      'assets/sprites/rewards/stamp_claimed.png',
                      key: Key('stamp-$day'),
                      width: u * 6.4,
                    ),
                  ),
              ],
            ),
            SizedBox(height: u * 1.4),
            line(amount == null ? ' ' : formatChips(amount)),
          ],
        ),
      ),
    );
  }
}

/// Vídeos do dia: um traço por vídeo e um botão só, para o **próximo**. Uso, espera e valor vêm do
/// servidor (`usedToday`, `nextAvailableAt`, `amount`); nada é creditado aqui.
class _Videos extends StatefulWidget {
  const _Videos({required this.controller});

  final RewardsController controller;

  @override
  State<_Videos> createState() => _VideosState();
}

class _VideosState extends State<_Videos> {
  Timer? _ticker;

  RewardsController get _c => widget.controller;

  @override
  void dispose() {
    _ticker?.cancel();
    super.dispose();
  }

  /// Enquanto o servidor pede espera, redesenha a cada segundo (`deadline − serverNow`).
  void _syncTicker(bool waiting) {
    if (waiting && _ticker == null) {
      _ticker = Timer.periodic(const Duration(seconds: 1), (_) {
        if (mounted) setState(() {});
      });
    } else if (!waiting) {
      _ticker?.cancel();
      _ticker = null;
    }
  }

  @override
  Widget build(BuildContext context) {
    final u = Clareira.unit(context);
    final ads = _c.status!.ads;
    final done = ads.usedToday >= ads.max;
    final wait = done ? null : _c.untilNextVideo();
    _syncTicker(wait != null);
    final busy = _c.video != VideoPhase.idle;
    final actionable = !done && _c.videoEnabled && wait == null && !busy;
    final next = ads.usedToday + 1;
    final amount = formatChips(ads.amount);

    final String label;
    final String semantics;
    if (done) {
      label = 'Concluído';
      semantics = 'Vídeos de hoje concluídos';
    } else if (busy) {
      label = _c.video == VideoPhase.opening
          ? 'Abrindo vídeo...'
          : 'Confirmando...';
      semantics = 'Vídeo $next, $label';
    } else if (wait != null) {
      label = 'Em ${formatCountdown(wait)}';
      semantics = 'Vídeo $next, libera em ${formatCountdown(wait)}';
    } else {
      label = 'Assistir';
      semantics = actionable
          ? 'Assistir ao vídeo $next para ganhar $amount fichas'
          : 'Vídeo $next, indisponível por enquanto';
    }
    const line = BorderSide(color: Color(0xFF485B3C), width: 2);
    return Container(
      padding: EdgeInsets.symmetric(vertical: u * 3),
      decoration: const BoxDecoration(
        border: Border(top: line, bottom: line),
      ),
      child: Row(
        children: <Widget>[
          Expanded(
            child: Semantics(
              label:
                  'Vídeos de hoje: ${ads.usedToday} de ${ads.max}, '
                  '$amount fichas por vídeo',
              excludeSemantics: true,
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: <Widget>[
                  MixedText(
                    'Vídeos · ${ads.usedToday}/${ads.max}',
                    key: const Key('rewards-video-count'),
                    style: LimiarText.body.copyWith(
                      fontSize: u * 5.1,
                      color: Clareira.cream,
                    ),
                  ),
                  const SizedBox(height: 2),
                  MixedText(
                    '+$amount fichas por vídeo',
                    align: TextAlign.left,
                    style: LimiarText.body.copyWith(
                      fontSize: u * 4.1,
                      color: const Color(0xFFC3D5AD),
                    ),
                  ),
                  const SizedBox(height: 8),
                  Row(
                    children: <Widget>[
                      for (var i = 0; i < ads.max; i++)
                        Flexible(
                          child: Container(
                            key: Key(
                              'slot-$i-${i < ads.usedToday ? 'done' : 'open'}',
                            ),
                            margin: const EdgeInsets.only(right: 4),
                            constraints: BoxConstraints(maxWidth: u * 10),
                            height: 6,
                            color: i < ads.usedToday
                                ? const Color(0xFFEFD283)
                                : const Color(0xFF24463B),
                          ),
                        ),
                    ],
                  ),
                ],
              ),
            ),
          ),
          const SizedBox(width: 8),
          SizedBox(
            width: u * 38,
            child: StoneButton(
              key: const Key('rewards-watch'),
              label: label,
              semanticsLabel: semantics,
              play: label == 'Assistir',
              onTap: actionable ? _c.watchVideo : null,
            ),
          ),
        ],
      ),
    );
  }
}

/// Contagem até `nextResetUtc`: sempre `deadline − serverNow` (`ServerClock`), recalculada a cada
/// segundo. Ao chegar a zero pede o status novo uma vez.
class Countdown extends StatefulWidget {
  const Countdown({super.key, required this.controller});

  final RewardsController controller;

  @override
  State<Countdown> createState() => _CountdownState();
}

class _CountdownState extends State<Countdown> {
  Timer? _timer;
  bool _fired = false;

  @override
  void initState() {
    super.initState();
    _timer = Timer.periodic(const Duration(seconds: 1), (_) => _tick());
  }

  void _tick() {
    final left = widget.controller.untilReset();
    if (left == Duration.zero) {
      if (!_fired) {
        _fired = true;
        unawaited(widget.controller.onResetReached());
      }
    } else {
      _fired = false;
    }
    if (mounted) setState(() {});
  }

  @override
  void dispose() {
    _timer?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final text = formatCountdown(widget.controller.untilReset());
    return Semantics(
      label: 'Próxima recompensa em $text',
      excludeSemantics: true,
      child: Row(
        mainAxisAlignment: MainAxisAlignment.center,
        children: <Widget>[
          Text(
            'Renova em ',
            style: LimiarText.body.copyWith(color: const Color(0xFFB4CBB7)),
          ),
          Text(
            text,
            key: const Key('rewards-countdown'),
            style: LimiarText.digitsIn(LimiarText.body)
                .copyWith(color: const Color(0xFFF0DA9D)),
          ),
        ],
      ),
    );
  }
}
