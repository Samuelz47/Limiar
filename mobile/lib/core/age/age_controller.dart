/// Idade na abertura (M4-T43, `docs/05` §4.9, `docs/04` A4): decide se o jogo pode abrir e se a compra
/// de fichas pode aparecer.
///
/// O resultado vive só aqui, na memória desta abertura. São duas travas que não dependem uma da outra
/// e leem [AgeController.entered]: o `AgeGate` só monta o jogo, e a `AuthSession` só cria, renova e
/// entrega sessão, com `true`.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';

import 'age_signal.dart';

enum AgeStage {
  /// Esperando a 1ª resposta desta abertura. Nada foi liberado.
  checking,

  /// O jogo está aberto (18 ou mais, ou sem sinal).
  entered,

  /// A loja informou menor de 18.
  blocked,
}

/// O que a espera mostra (`docs/05` §4.9.1).
enum AgeWait {
  /// Só o fundo.
  silent,

  /// `Conferindo sua idade com a loja…`
  message,

  /// O texto e o botão para não esperar mais.
  skippable,
}

class AgeController extends ChangeNotifier {
  AgeController({
    required AgeSignalSource source,
    this.onEnter,
    this.onBlock,
    this.messageAfter = const Duration(seconds: 1),
    this.skippableAfter = const Duration(seconds: 10),
    this.giveUpAfter = const Duration(minutes: 2),
  }) : _source = source;

  final AgeSignalSource _source;

  /// O jogo foi liberado (a 1ª vez, ou de novo depois de um bloqueio).
  final VoidCallback? onEnter;

  /// O sinal de menor chegou com o jogo aberto.
  final VoidCallback? onBlock;

  final Duration messageAfter;
  final Duration skippableAfter;

  /// Depois disso o pedido conta como sem resposta e um novo pode ser feito.
  final Duration giveUpAfter;

  AgeStage _stage = AgeStage.checking;
  AgeWait? _wait;
  List<Timer> _waitTimers = const <Timer>[];
  bool _adult = false;
  bool _started = false;
  bool _disposed = false;

  int _lastRequest = 0;
  Completer<void>? _pending;
  Timer? _expiry;

  AgeStage get stage => _stage;

  /// Trava do jogo, da sessão e dos anúncios.
  bool get entered => _stage == AgeStage.entered;

  /// A espera na tela, ou `null` quando não há uma.
  AgeWait? get wait => _wait;

  /// Só um sinal de 18 ou mais, lido nesta abertura, libera a compra de fichas (`docs/02` §8.3).
  bool get purchaseCleared => entered && _adult;

  /// Faz o pedido da abertura. Só a 1ª chamada vale.
  void start() {
    if (_started || _disposed) return;
    _started = true;
    _startWait();
    unawaited(_ask());
  }

  /// `CONFERIR DE NOVO` na tela de bloqueio.
  void recheck() {
    if (_disposed || _stage != AgeStage.blocked || _wait != null) return;
    _startWait();
    unawaited(_ask());
  }

  /// `ENTRAR SEM CONFIRMAR` ou `VOLTAR`, que só existem com [AgeWait.skippable].
  void skipWait() {
    if (_wait == AgeWait.skippable) _finishWait();
  }

  /// Refaz o pedido por um toque na tela de compra. Devolve [purchaseCleared] quando a loja responde,
  /// ou depois de [giveUpAfter] sem resposta. Um sinal de menor bloqueia o app, como na abertura.
  Future<bool> recheckForPurchase() async {
    if (_disposed || !entered) return false;
    if (!purchaseCleared) await _ask();
    return purchaseCleared;
  }

  /// Um pedido por vez: quem pede com outro em voo espera o mesmo. Completa com a resposta ou com o
  /// prazo.
  Future<void> _ask() {
    final current = _pending;
    if (current != null) return current.future;
    final id = ++_lastRequest;
    final pending = _pending = Completer<void>();
    _expiry = Timer(giveUpAfter, _settle);
    unawaited(_listen(id));
    return pending.future;
  }

  Future<void> _listen(int id) async {
    AgeSignal signal;
    try {
      signal = await _source.check();
    } on Object {
      signal = AgeSignal.none;
    }
    if (_disposed) return;
    final newest = id == _lastRequest;
    switch (signal) {
      case AgeSignal.minor:
        _block(); // vale mesmo de um pedido velho
      case AgeSignal.adult when newest:
        _adult = true;
        _enter();
      case AgeSignal.adult || AgeSignal.none:
        break;
    }
    if (newest) _settle();
  }

  /// O pedido atual acabou: respondido, ou sem resposta no prazo.
  void _settle() {
    final pending = _pending;
    if (pending == null) return;
    _expiry?.cancel();
    _pending = null;
    _finishWait();
    pending.complete();
  }

  void _enter() {
    _clearWait();
    if (_stage != AgeStage.entered) {
      _stage = AgeStage.entered;
      onEnter?.call();
    }
    notifyListeners();
  }

  void _block() {
    _adult = false;
    final wasOpen = entered;
    final changed = _stage != AgeStage.blocked;
    _stage = AgeStage.blocked;
    if (wasOpen) onBlock?.call();
    if (changed) {
      _clearWait();
      notifyListeners();
    }
  }

  void _startWait() {
    _wait = AgeWait.silent;
    _waitTimers = <Timer>[
      Timer(messageAfter, () => _setWait(AgeWait.message)),
      Timer(skippableAfter, () => _setWait(AgeWait.skippable)),
    ];
    notifyListeners();
  }

  void _setWait(AgeWait next) {
    _wait = next;
    notifyListeners();
  }

  void _clearWait() {
    for (final t in _waitTimers) {
      t.cancel();
    }
    _waitTimers = const <Timer>[];
    _wait = null;
  }

  /// Fim da espera sem sinal novo: na abertura, entra; no bloqueio, continua bloqueado.
  void _finishWait() {
    if (_wait == null) return;
    _clearWait();
    if (_stage == AgeStage.checking) {
      _enter();
    } else {
      notifyListeners();
    }
  }

  @override
  void dispose() {
    _disposed = true;
    _clearWait();
    _expiry?.cancel();
    super.dispose();
  }
}
