/// Estado da tela de Recompensas (M4-T6): carrega o status do servidor e envia a intenção de
/// resgatar. Não calcula recompensa, sequência nem saldo (`AGENTS.md` §4, regra 1): guarda o que o
/// servidor devolveu e mostra o saldo do próprio resgate.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';

import '../../core/audio/sfx_service.dart';
import '../../core/auth/rest_client.dart';
import '../../core/time/server_clock.dart';
import '../table/fx/haptics.dart';
import 'rewards_api.dart';

enum RewardsPhase { loading, ready, claiming, failed }

const String kRewardsLoadError =
    'Não foi possível carregar as recompensas. Tente de novo.';
const String kRewardsNetworkError =
    'Sem conexão com o servidor. Tente de novo.';
const String kRewardsClaimError =
    'Não foi possível resgatar agora. Tente de novo.';

class RewardsController extends ChangeNotifier {
  RewardsController({
    required RewardsApi api,
    required ServerClock clock,
    SfxService? sfx,
    Haptics? haptics,
  })  : _api = api,
        _clock = clock,
        _sfx = sfx,
        _haptics = haptics;

  final RewardsApi _api;
  final ServerClock _clock;
  final SfxService? _sfx;
  final Haptics? _haptics;

  RewardsPhase _phase = RewardsPhase.loading;
  RewardsStatus? _status;
  String? _error;
  ClaimResult? _lastClaim;
  bool _disposed = false;

  RewardsPhase get phase => _phase;

  /// Último status do servidor (`null` até o primeiro carregamento).
  RewardsStatus? get status => _status;

  /// Mensagem de erro em PT-BR, ou `null`.
  String? get error => _error;

  /// Resgate que acabou de acontecer (para o selo e o aviso do valor).
  ClaimResult? get lastClaim => _lastClaim;

  /// Saldo mostrado: sempre o último que o servidor mandou (status ou resgate).
  int? get balance => _status?.balance;

  /// Tempo até o próximo reset, pelo relógio do servidor (`deadline − serverNow`).
  Duration untilReset() {
    final s = _status;
    if (s == null) return Duration.zero;
    return _clock.remaining(s.nextResetEpochMs);
  }

  Future<void> load() async {
    if (_phase == RewardsPhase.claiming) return;
    _error = null;
    if (_status == null) _phase = RewardsPhase.loading;
    _notify();
    try {
      _status = await _api.status();
      _phase = RewardsPhase.ready;
    } on RestNetworkException {
      _fail(kRewardsNetworkError);
    } on RewardsFormatException {
      _fail(kRewardsLoadError);
    }
    _notify();
  }

  /// Envia a intenção de resgatar. O saldo novo é o do servidor.
  Future<void> claim() async {
    final s = _status;
    if (_phase != RewardsPhase.ready || s == null || s.dailyLogin.claimedToday) {
      return;
    }
    _error = null;
    _phase = RewardsPhase.claiming;
    _notify();
    final outcome = await _api.claim();
    switch (outcome) {
      case ClaimOk(:final result):
        _lastClaim = result;
        // o servidor é a verdade: recarrega o status completo, mas o saldo do resgate já vale
        _status = RewardsStatus(
          dailyLogin: DailyLoginStatus(
            claimedToday: true,
            streakDay: result.streakDay,
            nextAmount: s.dailyLogin.nextAmount,
          ),
          ads: s.ads,
          nextResetEpochMs: s.nextResetEpochMs,
          balance: result.balance,
        );
        _phase = RewardsPhase.ready;
        _sfx?.play(Sfx.purchase);
        _haptics?.play(HapticKind.medium);
        _notify();
        unawaited(_refreshQuietly());
        return;
      case ClaimAlready():
        _phase = RewardsPhase.ready;
        _notify();
        await load(); // outro aparelho resgatou: mostra o estado do servidor
        return;
      case ClaimFailed(:final networkError):
        _phase = RewardsPhase.ready;
        _error = networkError ? kRewardsNetworkError : kRewardsClaimError;
        _notify();
    }
  }

  /// O reset passou (contagem chegou a zero): pede o status novo.
  Future<void> onResetReached() => load();

  Future<void> _refreshQuietly() async {
    try {
      final fresh = await _api.status();
      _status = fresh;
      _notify();
    } on Object {
      // o estado do resgate já está na tela; a próxima abertura recarrega
    }
  }

  void _fail(String message) {
    _error = message;
    _phase = _status == null ? RewardsPhase.failed : RewardsPhase.ready;
  }

  void _notify() {
    if (!_disposed) notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    super.dispose();
  }
}
