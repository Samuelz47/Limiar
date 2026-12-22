/// Estado da tela de Recompensas (M4-T6): carrega o status do servidor e envia a intenção de
/// resgatar. Não calcula recompensa, sequência nem saldo (`AGENTS.md` §4, regra 1): guarda o que o
/// servidor devolveu e mostra o saldo do próprio resgate.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';

import '../../core/ads/ads_api.dart' show AdRefusal;
import '../../core/ads/rewarded_service.dart';
import '../../core/audio/sfx_service.dart';
import '../../core/auth/auth_api.dart';
import '../../core/auth/rest_client.dart';
import '../../core/time/server_clock.dart';
import '../../core/pixel/format_chips.dart';
import '../table/fx/haptics.dart';
import 'rewards_api.dart';

enum RewardsPhase { loading, ready, claiming, failed }

/// Onde está o vídeo recompensado (M4-T8): `opening` = sessão no servidor, anúncio carregando e na
/// tela; `confirming` = o anúncio acabou e o app espera o servidor confirmar o crédito.
enum VideoPhase { idle, opening, confirming }

const String kRewardsLoadError =
    'Não foi possível carregar as recompensas. Tente de novo.';
const String kRewardsNetworkError =
    'Sem conexão com o servidor. Tente de novo.';
const String kRewardsClaimError =
    'Não foi possível resgatar agora. Tente de novo.';

/// Erro inesperado no resgate: o pedido pode ter chegado ao servidor, então o texto não afirma que
/// creditou nem que não creditou. Tentar de novo é seguro (um resgate por dia, `docs/02` §3).
const String kRewardsClaimUnknown =
    'Não foi possível confirmar o resgate. Tente de novo.';

const String kVideoAbandoned =
    'Assista ao vídeo até o fim para ganhar as fichas.';
const String kVideoSeated = 'Saia da mesa para assistir a um vídeo.';
const String kVideoDailyLimit =
    'Você já assistiu aos vídeos de hoje. Volte amanhã.';
const String kVideoCooldown = 'Aguarde um instante para o próximo vídeo.';
const String kVideoRateLimited = 'Muitos pedidos. Tente de novo em instantes.';
const String kVideoNoAd = 'Nenhum vídeo disponível agora. Tente mais tarde.';
const String kVideoNoAdUnit = 'Vídeos indisponíveis nesta versão.';
const String kVideoConsent =
    'Para assistir a vídeos, responda ao aviso de privacidade.';
const String kVideoNotSignedIn =
    'Sua conta ainda não está pronta. Tente de novo.';
const String kVideoFailed =
    'Não foi possível abrir o vídeo agora. Tente de novo.';
const String kVideoPending =
    'Vídeo concluído. As fichas entram quando o servidor confirmar.';

/// Quantas consultas ao status depois do vídeo e de quanto em quanto tempo (`docs/02` §3.4: a cada
/// 1 s, até 10 s).
const int kVideoPollAttempts = 10;
const Duration kVideoPollInterval = Duration(seconds: 1);

/// Sessão que só o jogador destrava: o `AuthGate` mostra o aviso. O resto (refresh sem rede, 5xx,
/// limite de taxa) é tratado como falha de rede.
bool _sessionHeld(AuthException e) => switch (e.failure) {
      AuthFailure.invalidRefresh ||
      AuthFailure.accountBanned ||
      AuthFailure.guestLimit =>
        true,
      AuthFailure.rateLimited ||
      AuthFailure.invalidRequest ||
      AuthFailure.network ||
      AuthFailure.server =>
        false,
    };

class RewardsController extends ChangeNotifier {
  RewardsController({
    required RewardsApi api,
    required ServerClock clock,
    SfxService? sfx,
    Haptics? haptics,
    RewardedService? rewarded,
    Future<void> Function(Duration)? delay,
    this.pollAttempts = kVideoPollAttempts,
    this.pollInterval = kVideoPollInterval,
  })  : _api = api,
        _clock = clock,
        _sfx = sfx,
        _haptics = haptics,
        _rewarded = rewarded,
        _delay = delay ?? Future<void>.delayed;

  final RewardsApi _api;
  final ServerClock _clock;
  final SfxService? _sfx;
  final Haptics? _haptics;
  final RewardedService? _rewarded;
  final Future<void> Function(Duration) _delay;

  /// Consultas ao status depois do vídeo e o intervalo entre elas.
  final int pollAttempts;
  final Duration pollInterval;

  RewardsPhase _phase = RewardsPhase.loading;
  RewardsStatus? _status;
  String? _error;
  ClaimResult? _lastClaim;
  bool _disposed = false;
  VideoPhase _video = VideoPhase.idle;
  String? _notice;

  RewardsPhase get phase => _phase;

  /// Último status do servidor (`null` até o primeiro carregamento).
  RewardsStatus? get status => _status;

  /// Mensagem de erro em PT-BR, ou `null`.
  String? get error => _error;

  /// Há vídeo recompensado neste build (serviço ligado). Sem ele, os slots só mostram o estado.
  bool get videoEnabled => _rewarded != null;

  VideoPhase get video => _video;

  /// Aviso que não é erro (vídeo confirmado, recompensa pendente), ou `null`.
  String? get notice => _notice;

  /// Epoch ms em que o próximo vídeo libera, pelo servidor; `null` se pode assistir agora.
  int? get nextVideoAt => _status?.ads.nextAvailableAt;

  /// Tempo até o próximo vídeo liberar, pelo relógio do servidor; `null` se já pode.
  Duration? untilNextVideo() {
    final next = nextVideoAt;
    if (next == null) return null;
    final left = _clock.remaining(next);
    return left > Duration.zero ? left : null;
  }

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
    _notice = null;
    if (_status == null) _phase = RewardsPhase.loading;
    _notify();
    try {
      _status = await _api.status();
      _phase = RewardsPhase.ready;
    } on RestNetworkException {
      _fail(kRewardsNetworkError);
    } on RewardsFormatException {
      _fail(kRewardsLoadError);
    } on AuthException catch (e) {
      _fail(_sessionHeld(e) ? kRewardsLoadError : kRewardsNetworkError);
    } on Object {
      // Keychain/Keystore, TLS etc.: a tela nunca fica em `loading` (P-248)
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
    final ClaimOutcome outcome;
    try {
      outcome = await _api.claim();
    } on AuthException catch (e) {
      // o token não saiu: nada foi resgatado; o botão volta
      _phase = RewardsPhase.ready;
      if (!_sessionHeld(e)) _error = kRewardsNetworkError;
      _notify();
      return;
    } on Object {
      // desfecho desconhecido: o botão volta e o saldo segue o último do servidor (P-248)
      _phase = RewardsPhase.ready;
      _error = kRewardsClaimUnknown;
      _notify();
      return;
    }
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

  /// Envia a intenção de assistir a um vídeo (`docs/02` §3.4). Quem credita é o servidor, pelo SSV:
  /// aqui o app só mostra o anúncio e depois **consulta** o status até o servidor confirmar.
  Future<void> watchVideo() async {
    final service = _rewarded;
    final s = _status;
    if (service == null ||
        s == null ||
        _phase != RewardsPhase.ready ||
        _video != VideoPhase.idle ||
        s.ads.usedToday >= s.ads.max) {
      return;
    }
    _error = null;
    _notice = null;
    _video = VideoPhase.opening;
    _notify();
    try {
      final outcome = await service.watch();
      switch (outcome) {
        case RewardedBusy():
          break;
        case RewardedCompleted():
          // `onUserEarnedReward` não credita nada (MOB-06): só dispara a consulta ao servidor.
          await _confirmVideo(baseline: s.ads.usedToday);
        case RewardedAbandoned():
          _error = kVideoAbandoned;
        case RewardedRefused(:final reason):
          _error = switch (reason) {
            AdRefusal.seated => kVideoSeated,
            AdRefusal.dailyLimit => kVideoDailyLimit,
            AdRefusal.cooldown => kVideoCooldown,
            AdRefusal.rateLimited => kVideoRateLimited,
          };
          unawaited(_refreshQuietly()); // traz o `nextAvailableAt` do servidor
        case RewardedUnavailable(:final block):
          _error = switch (block) {
            RewardedBlock.notSignedIn => kVideoNotSignedIn,
            RewardedBlock.noAdUnit => kVideoNoAdUnit,
            RewardedBlock.noAd => kVideoNoAd,
            RewardedBlock.consentRequired => kVideoConsent,
          };
        case RewardedFailed(:final networkError):
          _error = networkError ? kRewardsNetworkError : kVideoFailed;
      }
    } on AuthException catch (e) {
      // a sessão do vídeo não saiu (o pedido não chegou ao servidor)
      if (!_sessionHeld(e)) _error = kRewardsNetworkError;
    } on Object {
      // Keychain/Keystore, TLS etc.: a tela destrava e o jogador é avisado (P-273)
      _error = kVideoFailed;
    } finally {
      _video = VideoPhase.idle;
      _notify();
    }
  }

  /// Consulta o status a cada [pollInterval], até [pollAttempts] vezes, esperando `usedToday` passar
  /// de [baseline]. O saldo mostrado é sempre o do servidor; nada é somado aqui.
  Future<void> _confirmVideo({required int baseline}) async {
    _video = VideoPhase.confirming;
    _notify();
    for (var i = 0; i < pollAttempts && !_disposed; i++) {
      RewardsStatus? fresh;
      try {
        fresh = await _api.status();
      } on Object {
        // sem rede, resposta fora do contrato, token ou Keychain/Keystore neste instante: o vídeo
        // já foi visto, então tenta de novo na próxima volta (P-273)
      }
      if (_disposed) return;
      if (fresh != null && fresh.ads.usedToday > baseline) {
        _status = fresh;
        _notice =
            'Vídeo confirmado: +${formatChips(fresh.ads.amount)} fichas.';
        _sfx?.play(Sfx.purchase);
        _haptics?.play(HapticKind.medium);
        return;
      }
      if (i < pollAttempts - 1) await _delay(pollInterval);
    }
    if (!_disposed) _notice = kVideoPending;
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
