/// Tela de Recompensas (`docs/05` §3.3 e §4.2, M4-T6, D-061): calendário de 7 dias em fases da lua,
/// `RESGATAR` na zona do polegar, 3 slots de vídeo e a contagem até `nextResetUtc`.
///
/// Só mostra o que o servidor devolveu. Os estados do tile (resgatado, hoje, futuro) são
/// **leitura** de `streakDay` e `claimedToday`: nenhum valor, dia ou saldo é calculado aqui.
library;

import 'dart:async';

import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../lobby/lobby_screen.dart' show LobbyButton;
import '../table/fx/pop_digits.dart';
import '../table/widgets/settings_sheet.dart' show IconSprite;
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

class _RewardsScreenState extends State<RewardsScreen> {
  @override
  void initState() {
    super.initState();
    unawaited(widget.controller.load());
  }

  @override
  Widget build(BuildContext context) {
    return ColoredBox(
      color: LimiarColors.felt900,
      child: SafeArea(
        child: ListenableBuilder(
          listenable: widget.controller,
          builder: (context, _) =>
              ContentWidth(child: _body(context, widget.controller)),
        ),
      ),
    );
  }

  Widget _body(BuildContext context, RewardsController c) {
    final s = c.status;
    return Padding(
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: <Widget>[
          Row(
            children: <Widget>[
              if (widget.onBack != null)
                LobbyButton(label: 'VOLTAR', onTap: widget.onBack),
              if (widget.onBack != null) const SizedBox(width: 12),
              Expanded(child: Text('Recompensas', style: LimiarText.title)),
            ],
          ),
          const SizedBox(height: 12),
          Expanded(
            child: s == null
                ? Center(
                    child: Text(
                      c.phase == RewardsPhase.failed
                          ? (c.error ?? kRewardsLoadError)
                          : 'Carregando...',
                      key: const Key('rewards-placeholder'),
                      textAlign: TextAlign.center,
                      style: LimiarText.body,
                    ),
                  )
                : SingleChildScrollView(child: _content(c, s)),
          ),
          if (c.notice != null && s != null) _NoticeBanner(text: c.notice!),
          if (c.error != null && s != null) _ErrorBanner(text: c.error!),
          if (s != null && c.phase == RewardsPhase.failed)
            LobbyButton(label: 'TENTAR DE NOVO', onTap: c.load),
          if (s != null) _claimButton(c, s),
          if (s == null && c.phase == RewardsPhase.failed)
            LobbyButton(label: 'TENTAR DE NOVO', onTap: c.load),
        ],
      ),
    );
  }

  Widget _content(RewardsController c, RewardsStatus s) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: <Widget>[
        Text('Seu saldo', style: LimiarText.caption),
        const SizedBox(height: 4),
        Align(
          alignment: Alignment.centerLeft,
          child: Semantics(
            label: 'Saldo ${formatChips(s.balance)} fichas',
            child: ExcludeSemantics(
              child: PopDigits(
                s.balance,
                key: const Key('rewards-balance'),
                scale: 3,
                color: LimiarColors.gold300,
                shadowColor: LimiarColors.ink900,
              ),
            ),
          ),
        ),
        const SizedBox(height: 16),
        Text('Login diário', style: LimiarText.label),
        const SizedBox(height: 8),
        Wrap(
          alignment: WrapAlignment.center,
          spacing: 8,
          runSpacing: 4,
          children: <Widget>[
            for (var d = 1; d <= kStreakDays; d++)
              DayTile(day: d, state: dayStateFor(d, s.dailyLogin)),
          ],
        ),
        const SizedBox(height: 16),
        Text('Vídeos de hoje', style: LimiarText.label),
        const SizedBox(height: 8),
        for (var i = 0; i < s.ads.max; i++) ...<Widget>[
          _VideoSlot(index: i, controller: c),
          const SizedBox(height: 8),
        ],
        const SizedBox(height: 8),
        Countdown(controller: c),
      ],
    );
  }

  Widget _claimButton(RewardsController c, RewardsStatus s) {
    final d = s.dailyLogin;
    final busy = c.phase == RewardsPhase.claiming;
    final String label;
    if (d.claimedToday) {
      label = 'RESGATADO';
    } else {
      label = 'RESGATAR +${formatChips(d.nextAmount)}';
    }
    return Padding(
      padding: const EdgeInsets.only(top: 8),
      child: LobbyButton(
        label: label,
        style: PixelPanelStyle.primary,
        onTap: (d.claimedToday || busy) ? null : c.claim,
      ),
    );
  }
}

/// Um dia do calendário: lua da fase do dia, selo se resgatado, borda dourada piscando se é hoje,
/// cinza com cadeado se futuro (o halo do dia 7 continua aceso).
class DayTile extends StatefulWidget {
  const DayTile({super.key, required this.day, required this.state});

  final int day;
  final DayState state;

  @override
  State<DayTile> createState() => _DayTileState();
}

class _DayTileState extends State<DayTile> with SingleTickerProviderStateMixin {
  late final AnimationController _blink = AnimationController(
    vsync: this,
    duration: const Duration(milliseconds: 700),
  );

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final reduce = MediaQuery.maybeDisableAnimationsOf(context) ?? false;
    final blinking = widget.state == DayState.available && !reduce;
    if (blinking && !_blink.isAnimating) {
      unawaited(_blink.repeat(reverse: true));
    } else if (!blinking && _blink.isAnimating) {
      _blink
        ..stop()
        ..value = 0;
    }
  }

  @override
  void didUpdateWidget(DayTile old) {
    super.didUpdateWidget(old);
    if (old.state != widget.state) didChangeDependencies();
  }

  @override
  void dispose() {
    _blink.dispose();
    super.dispose();
  }

  static const ColorFilter _grey = ColorFilter.matrix(<double>[
    0.2126, 0.7152, 0.0722, 0, 0, //
    0.2126, 0.7152, 0.0722, 0, 0,
    0.2126, 0.7152, 0.0722, 0, 0,
    0, 0, 0, 1, 0,
  ]);

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final side = grid.toDp(32);
    final stampSide = grid.toDp(20);
    final state = widget.state;
    final day = widget.day;
    final label = switch (state) {
      DayState.claimed => 'Dia $day, resgatado',
      DayState.available => 'Dia $day, disponível hoje',
      DayState.future => 'Dia $day, bloqueado',
    };
    // dia 7 futuro: o halo dourado fica aceso, sem o filtro cinza
    final grey = state == DayState.future && day != kStreakDays;
    Widget moon = Image.asset(
      'assets/sprites/rewards/moon_day_$day.png',
      key: Key('moon-$day'),
      width: side,
      height: side,
      fit: BoxFit.fill,
      filterQuality: FilterQuality.none,
      isAntiAlias: false,
      gaplessPlayback: true,
      excludeFromSemantics: true,
    );
    if (grey) moon = ColorFiltered(colorFilter: _grey, child: moon);
    return Semantics(
      label: label,
      excludeSemantics: true,
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: <Widget>[
          AnimatedBuilder(
            animation: _blink,
            builder: (context, child) {
              final style = state == DayState.available
                  ? PixelPanelStyle.surface.copyWith(
                      border: Color.lerp(
                        LimiarColors.gold500,
                        LimiarColors.ink900,
                        _blink.value,
                      ),
                    )
                  : PixelPanelStyle.surface;
              return PixelPanel(
                key: Key('day-$day-${state.name}'),
                style: style,
                paddingAp: Spacing.s2,
                child: child,
              );
            },
            child: Stack(
              alignment: Alignment.center,
              children: <Widget>[
                moon,
                if (state == DayState.claimed)
                  Positioned(
                    right: 0,
                    bottom: 0,
                    child: Image.asset(
                      'assets/sprites/rewards/stamp_claimed.png',
                      key: Key('stamp-$day'),
                      width: stampSide,
                      height: stampSide,
                      fit: BoxFit.fill,
                      filterQuality: FilterQuality.none,
                      isAntiAlias: false,
                      excludeFromSemantics: true,
                    ),
                  ),
                if (state == DayState.future)
                  IconSprite('lock', key: Key('lock-$day'), sizeAp: 12),
              ],
            ),
          ),
          const SizedBox(height: 2),
          Text('Dia $day', style: LimiarText.caption),
        ],
      ),
    );
  }
}

/// Slot de vídeo. O estado vem do servidor (`usedToday`, `nextAvailableAt`); o único slot com ação
/// é o **próximo** (`index == usedToday`), e só se o build tem vídeo e o servidor não pediu espera.
/// O valor mostrado é o `amount` do servidor; nada é creditado aqui.
class _VideoSlot extends StatefulWidget {
  const _VideoSlot({required this.index, required this.controller});

  final int index;
  final RewardsController controller;

  @override
  State<_VideoSlot> createState() => _VideoSlotState();
}

class _VideoSlotState extends State<_VideoSlot> {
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
        if (!mounted) return;
        if (_c.untilNextVideo() == null) {
          _ticker?.cancel();
          _ticker = null;
        }
        setState(() {});
      });
    } else if (!waiting && _ticker != null) {
      _ticker?.cancel();
      _ticker = null;
    }
  }

  @override
  Widget build(BuildContext context) {
    final ads = _c.status!.ads;
    final index = widget.index;
    final used = index < ads.usedToday;
    final isNext = index == ads.usedToday;
    final wait = isNext ? _c.untilNextVideo() : null;
    _syncTicker(wait != null);
    final busy = _c.video != VideoPhase.idle;
    final actionable = isNext && _c.videoEnabled && wait == null && !busy;

    final String label;
    final String semantics;
    if (used) {
      label = 'ASSISTIDO';
      semantics = 'Vídeo ${index + 1}, assistido';
    } else if (isNext && busy) {
      label = _c.video == VideoPhase.opening
          ? 'ABRINDO VÍDEO...'
          : 'CONFIRMANDO...';
      semantics = 'Vídeo ${index + 1}, $label';
    } else if (wait != null) {
      label = 'LIBERA EM ${formatCountdown(wait)}';
      semantics = 'Vídeo ${index + 1}, libera em ${formatCountdown(wait)}';
    } else if (actionable) {
      label = 'ASSISTIR +${formatChips(ads.amount)}';
      semantics =
          'Assistir ao vídeo ${index + 1} para ganhar ${formatChips(ads.amount)} fichas';
    } else {
      label = 'ASSISTIR +${formatChips(ads.amount)}';
      semantics = 'Vídeo ${index + 1}, indisponível por enquanto';
    }
    final textColor = used
        ? LimiarColors.text300
        : actionable
        ? PixelPanelStyle.button.onFill
        : PixelPanelStyle.disabled.onFill;

    Widget slot = PixelPanel(
      key: Key('slot-$index'),
      style: PixelPanelStyle.button,
      paddingAp: Spacing.s3,
      child: Row(
        children: <Widget>[
          if (used)
            Image.asset(
              'assets/sprites/rewards/stamp_claimed.png',
              width: PixelGrid.of(context).toDp(20),
              height: PixelGrid.of(context).toDp(20),
              fit: BoxFit.fill,
              filterQuality: FilterQuality.none,
              isAntiAlias: false,
              excludeFromSemantics: true,
            )
          else
            const IconSprite('video', sizeAp: 12),
          const SizedBox(width: 8),
          Expanded(
            child: Text(
              label,
              style: LimiarText.label.copyWith(color: textColor),
            ),
          ),
        ],
      ),
    );
    if (actionable) {
      slot = GestureDetector(
        key: Key('slot-$index-watch'),
        behavior: HitTestBehavior.opaque,
        onTap: _c.watchVideo,
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: kMinTouchTargetDp),
          child: slot,
        ),
      );
    }
    return Semantics(
      label: semantics,
      button: actionable,
      enabled: actionable || used ? null : false,
      excludeSemantics: true,
      child: slot,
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
      child: Column(
        children: <Widget>[
          Text('Próxima recompensa em', style: LimiarText.caption),
          Text(
            text,
            key: const Key('rewards-countdown'),
            style: LimiarText.title,
          ),
        ],
      ),
    );
  }
}

class _NoticeBanner extends StatelessWidget {
  const _NoticeBanner({required this.text});
  final String text;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: Semantics(
        liveRegion: true,
        child: PixelPanel(
          style: PixelPanelStyle.surface,
          paddingAp: Spacing.s3,
          child: Text(
            text,
            key: const Key('rewards-notice'),
            style: LimiarText.body,
          ),
        ),
      ),
    );
  }
}

class _ErrorBanner extends StatelessWidget {
  const _ErrorBanner({required this.text});
  final String text;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: Semantics(
        liveRegion: true,
        child: PixelPanel(
          style: PixelPanelStyle.danger,
          paddingAp: Spacing.s3,
          child: Text(
            text,
            key: const Key('rewards-error'),
            style: LimiarText.body.copyWith(
              color: PixelPanelStyle.danger.onFill,
            ),
          ),
        ),
      ),
    );
  }
}
