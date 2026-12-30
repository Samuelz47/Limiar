/// Juice da mesa (`docs/05` §5 e §6): liga o `TableStore` à [AnimationQueue], ao [SfxService] e
/// aos [Haptics], e desenha os efeitos de tela (shake, `uPulse`, fichas voando, faíscas, toast).
///
/// Só **reage** (`AGENTS.md` §4, regra 1): lê o estado e o último evento que o servidor mandou e
/// nunca escreve no store. A fila não segura o estado: a barra de ações, o timer e os números já
/// mostram o snapshot atual enquanto a animação corre por cima (`docs/05` §5.3).
library;

import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../contracts/contracts.dart';
import '../../../core/audio/sfx_service.dart';
import '../../../core/pixel/pixel.dart';
import '../layout/table_clock.dart';
import '../state/table_reducer.dart' show TablePhases;
import '../state/table_state.dart';
import '../state/table_store.dart';
import 'animation_queue.dart';
import 'haptics.dart';
import 'juice_cues.dart';
import 'juice_settings.dart';

/// Valor do `uPulse` do feltro.
@immutable
final class FeltPulse {
  const FeltPulse(this.value, this.color);

  static const FeltPulse none = FeltPulse(0, LimiarColors.crimson800);

  final double value;
  final Color color;
}

/// O que a mesa expõe aos widgets de baixo: efeitos visuais, flush da fila e os atalhos de
/// haptic/som de UI (toque em botão, passo do slider).
class FxController {
  FxController({required this.sfx, required this.haptics});

  final SfxService sfx;
  final Haptics haptics;

  /// Deslocamento do screen shake em dp (múltiplos de 1 ap).
  final ValueNotifier<Offset> shake = ValueNotifier<Offset>(Offset.zero);

  /// `uPulse` do feltro.
  final ValueNotifier<FeltPulse> pulse = ValueNotifier<FeltPulse>(
    FeltPulse.none,
  );

  /// Muda a cada flush da fila (fast-forward ou snapshot): quem anima termina na hora.
  final ValueNotifier<int> flushes = ValueNotifier<int>(0);

  final StreamController<JuiceCue> _visuals =
      StreamController<JuiceCue>.broadcast(sync: true);

  /// Efeitos visuais na hora em que tocam (já com o atraso aplicado).
  Stream<JuiceCue> get visuals => _visuals.stream;

  /// "Reduzir movimento" efetivo da mesa.
  bool reduceMotion = false;

  /// Toque em botão / seleção de carta / passo do slider (`docs/05` §5.4).
  void selection() => haptics.play(HapticKind.selection);

  /// Botão de UI fora da jogada (ajustes, som): `sfx_ui` + selection.
  void uiClick() {
    sfx.play(Sfx.ui);
    haptics.play(HapticKind.selection);
  }

  void emit(JuiceCue cue) {
    if (!_visuals.isClosed) _visuals.add(cue);
  }

  void dispose() {
    unawaited(_visuals.close());
    shake.dispose();
    pulse.dispose();
    flushes.dispose();
  }
}

/// Acesso ao [FxController] da mesa.
class FxScope extends InheritedWidget {
  const FxScope({super.key, required this.controller, required super.child});

  final FxController controller;

  static FxController? maybeOf(BuildContext context) =>
      context.dependOnInheritedWidgetOfExactType<FxScope>()?.controller;

  @override
  bool updateShouldNotify(FxScope old) => old.controller != controller;
}

/// Envolve a mesa: aplica "Reduzir movimento" à subárvore, roda a fila e o shake.
///
/// [overlay] desenha por cima (fichas, faíscas, toast) e recebe o controller; [child] é a mesa.
class TableFx extends ConsumerStatefulWidget {
  const TableFx({
    super.key,
    required this.child,
    this.overlay,
    this.random,
    this.elapsed,
  });

  final Widget child;
  final Widget? overlay;

  /// Sorteios cosméticos (pitch, direção do shake). Injetável nos testes.
  final math.Random? random;

  /// Relógio da fila (testes). Padrão: `Stopwatch`.
  final Duration Function()? elapsed;

  @override
  ConsumerState<TableFx> createState() => TableFxState();
}

/// Estado do [TableFx]. Público só para os testes lerem a fila.
class TableFxState extends ConsumerState<TableFx>
    with TickerProviderStateMixin {
  late final math.Random _random = widget.random ?? math.Random();
  late final FxController controller = FxController(
    sfx: SfxService(backend: ref.read(sfxBackendProvider), random: _random),
    haptics: Haptics(ref.read(hapticsSinkProvider)),
  );
  late final AnimationQueue queue = AnimationQueue(
    onBeat: _onBeat,
    onFlush: _onFlush,
    elapsed: widget.elapsed,
  );

  final List<Timer> _cueTimers = <Timer>[];
  final List<Timer> _tickTimers = <Timer>[];
  int? _tickTurnId;

  late final AnimationController _shakeAnim = AnimationController(vsync: this)
    ..addListener(_shakeTick);
  ShakeCue? _shakeCue;
  int _shakeStep = -1;
  Offset _shakeDir = Offset.zero;

  late final AnimationController _pulseAnim = AnimationController(vsync: this)
    ..addListener(_pulseTick);
  PulseCue? _pulseCue;

  @override
  void initState() {
    super.initState();
    _applySettings(ref.read(juiceSettingsProvider));
    ref.listenManual<TableState?>(tableStoreProvider, _onState);
    ref.listenManual<TurnDto?>(
      turnProvider,
      (_, turn) => _scheduleTicks(turn, ref.read(yourSeatProvider)),
      fireImmediately: true,
    );
  }

  @override
  void dispose() {
    queue.dispose();
    _cancel(_cueTimers);
    _cancel(_tickTimers);
    _shakeAnim.dispose();
    _pulseAnim.dispose();
    controller.haptics.dispose();
    controller.dispose();
    super.dispose();
  }

  static void _cancel(List<Timer> timers) {
    for (final t in timers) {
      t.cancel();
    }
    timers.clear();
  }

  void _applySettings(JuiceSettings s) {
    controller.sfx.enabled = s.sound;
    controller.haptics.enabled = s.vibration;
  }

  // ------------------------------------------------------------------ eventos

  void _onState(TableState? before, TableState? after) {
    if (after == null) {
      queue.clear();
      return;
    }
    final e = after.lastEvent;
    if (e != null &&
        !identical(e, before?.lastEvent) &&
        e.payload is TableSnapshotPayload) {
      // Reconexão/Resync: restaura o visual sem repetir som nem movimento.
      queue.clear();
      return;
    }
    // Passagem ao vivo de Showdown → Payout quando o relógio do servidor atinge `payoutAt`
    // (não há evento novo; a fila de animação nunca segura a mudança de fase, D-305).
    if (before != null &&
        before.view.phase == TablePhases.showdown &&
        after.view.phase == TablePhases.payout) {
      queue.add(payoutBeatFor(after, immediate: true));
      return;
    }
    if (e == null || identical(e, before?.lastEvent)) return;
    final beat = beatFor(before, after);
    if (beat != null) queue.add(beat);
  }

  void _onBeat(JuiceBeat beat) {
    _cueTimers.removeWhere((t) => !t.isActive);
    for (final cue in beat.cues) {
      if (cue.delay <= Duration.zero) {
        _play(cue);
      } else {
        _cueTimers.add(Timer(cue.delay, () => _play(cue)));
      }
    }
  }

  void _onFlush(QueueFlush reason) {
    _cancel(_cueTimers);
    _shakeAnim.stop();
    _pulseAnim.stop();
    controller.shake.value = Offset.zero;
    controller.pulse.value = FeltPulse.none;
    controller.flushes.value++;
  }

  void _play(JuiceCue cue) {
    if (!mounted) return;
    switch (cue) {
      case SfxCue(:final sfx):
        controller.sfx.play(sfx);
      case HapticCue(:final kind):
        controller.haptics.play(kind);
      case ShakeCue():
        if (!controller.reduceMotion) _startShake(cue);
      case PulseCue():
        _startPulse(cue);
      case ChipFlightCue() || SparksCue():
        // Com movimento reduzido, sem voos de ficha nem partículas (docs/05 §4.4, D-305).
        if (!controller.reduceMotion) controller.emit(cue);
      case LimitRollCue() || ToastCue() || SavedGlowCue():
        controller.emit(cue);
    }
  }

  // ------------------------------------------------------------ shake e pulso

  void _startShake(ShakeCue cue) {
    _shakeCue = cue;
    _shakeStep = -1;
    _shakeAnim
      ..duration = cue.duration
      ..forward(from: 0);
  }

  /// Amplitude com decaimento exponencial, nova direção a 30 Hz, arredondado para ap inteiro.
  void _shakeTick() {
    final cue = _shakeCue;
    if (cue == null) return;
    final t = _shakeAnim.value;
    if (t >= 1) {
      controller.shake.value = Offset.zero;
      return;
    }
    final ms = cue.duration.inMicroseconds * t / 1000;
    final step = (ms / (1000 / 30)).floor();
    if (step != _shakeStep) {
      _shakeStep = step;
      final a = _random.nextDouble() * 2 * math.pi;
      _shakeDir = Offset(math.cos(a), math.sin(a));
    }
    final amp = cue.amplitudeAp * math.exp(-4 * t);
    final ap = _apDp;
    controller.shake.value = Offset(
      (_shakeDir.dx * amp).roundToDouble() * ap,
      (_shakeDir.dy * amp).roundToDouble() * ap,
    );
  }

  double _apDp = 1;

  void _startPulse(PulseCue cue) {
    _pulseCue = cue;
    _pulseAnim
      ..duration = cue.duration
      ..forward(from: 0);
  }

  /// 0 → pico → 0.
  void _pulseTick() {
    final cue = _pulseCue;
    if (cue == null) return;
    final t = _pulseAnim.value;
    controller.pulse.value = FeltPulse(
      t >= 1 ? 0 : cue.peak * math.sin(math.pi * t),
      cue.color,
    );
  }

  // ------------------------------------------------- ticks dos 3 s finais

  /// `sfx_tick` + `mediumImpact` aos 3, 2 e 1 s do **seu** turno, pelo relógio do servidor
  /// (`deadline − serverNow`, nunca um contador local que começa no evento).
  void _scheduleTicks(TurnDto? turn, int? you) {
    final id = turn != null && turn.seat == you ? turn.turnId : null;
    if (id == _tickTurnId && id != null) return;
    _cancel(_tickTimers);
    _tickTurnId = id;
    if (turn == null || id == null) return;
    final now = ref.read(serverClockProvider).serverNowMs();
    for (final k in const <int>[3, 2, 1]) {
      final wait = turn.deadline - k * 1000 - now;
      if (wait < 0) continue;
      _tickTimers.add(
        Timer(Duration(milliseconds: wait), () {
          if (!mounted) return;
          controller.sfx.tick(k);
          controller.haptics.play(HapticKind.medium);
        }),
      );
    }
  }

  @override
  Widget build(BuildContext context) {
    final settings = ref.watch(juiceSettingsProvider);
    _applySettings(settings);

    final media = MediaQuery.of(context);
    final reduce = settings.reduceMotionIn(context);
    controller.reduceMotion = reduce;
    _apDp = PixelGrid.of(context).ap;
    if (reduce) {
      _shakeAnim.stop();
      controller.shake.value = Offset.zero;
    }

    return MediaQuery(
      data: media.copyWith(disableAnimations: reduce),
      child: FxScope(
        controller: controller,
        child: Stack(
          fit: StackFit.expand,
          children: <Widget>[
            ValueListenableBuilder<Offset>(
              valueListenable: controller.shake,
              builder: (context, offset, child) =>
                  Transform.translate(offset: offset, child: child),
              child: widget.child,
            ),
            if (widget.overlay != null)
              Positioned.fill(child: IgnorePointer(child: widget.overlay)),
          ],
        ),
      ),
    );
  }
}
