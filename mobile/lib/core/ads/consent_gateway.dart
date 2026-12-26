/// Implementação do [AdConsentGateway] sobre o UMP do `google_mobile_ads` (M4-T28, D-096, P-170).
/// Junto de `admob_gateway.dart`, é um dos **dois** únicos arquivos do app que importam o SDK, e só
/// usa os símbolos de consentimento (lista fechada em `test/core/ads/security_review_121_test.dart`;
/// um símbolo novo pede revisão do Security).
///
/// Nada aqui inicializa o SDK de anúncios nem pede anúncio: o `MobileAds.initialize` fica no
/// `admob_gateway.dart`, depois que este fluxo liberou `canRequestAds`.
library;

import 'dart:async';

import 'package:google_mobile_ads/google_mobile_ads.dart';

import '../../app/flavor.dart';
import 'consent.dart';

/// `--dart-define=ADMOB_UMP_DEBUG_GEOGRAPHY=<eea|other>`: força a região do UMP para testar o
/// formulário. **Só dev e staging**; em prod é ignorado.
const String _kDefinedDebugGeography =
    String.fromEnvironment('ADMOB_UMP_DEBUG_GEOGRAPHY');

/// `--dart-define=ADMOB_UMP_TEST_DEVICE=<hash>`: o hash do aparelho (aparece no log do SDK) que
/// ativa a região forçada. **Só dev e staging**; em prod é ignorado.
const String _kDefinedTestDevice =
    String.fromEnvironment('ADMOB_UMP_TEST_DEVICE');

/// O que o UMP recebe de configuração de teste, ou `null` (sempre `null` em prod).
///
/// Função pura e sem o SDK no retorno para ser testável: devolve `(geography, device)`.
({String geography, String device})? umpDebugConfig({
  required Flavor flavor,
  String geography = _kDefinedDebugGeography,
  String device = _kDefinedTestDevice,
}) {
  if (flavor == Flavor.prod) return null;
  final g = geography.trim().toLowerCase();
  final d = device.trim();
  if ((g != 'eea' && g != 'other') || d.isEmpty) return null;
  return (geography: g, device: d);
}

/// Por quanto tempo uma atualização bem-sucedida das informações de consentimento vale para o
/// Perfil (P-272, D-118). O processo do app pode viver dias em segundo plano, e a exigência do
/// Google pode mudar nesse meio-tempo.
const Duration kConsentInfoTtl = Duration(hours: 24);

class UmpConsentGateway implements AdConsentGateway {
  UmpConsentGateway({
    Flavor? flavor,
    ConsentInformation? information,
    Duration updateTimeout = const Duration(seconds: 20),
    DateTime Function()? now,
    bool Function()? isOpen,
  })  : _flavor = flavor ?? Flavor.current,
        _information = information,
        _updateTimeout = updateTimeout,
        _now = now ?? DateTime.now,
        _isOpen = isOpen ?? _alwaysOpen;

  static bool _alwaysOpen() => true;

  /// Trava da idade (`docs/05` §4.9.1): conferida de novo antes do formulário, porque a atualização
  /// pode demorar e o bloqueio pode aparecer nesse meio-tempo (SEC-R254-02).
  final bool Function() _isOpen;

  final Flavor _flavor;
  final ConsentInformation? _information;
  final Duration _updateTimeout;

  /// Relógio de parede, não monotônico: o monotônico não anda com o aparelho suspenso.
  final DateTime Function() _now;

  ConsentInformation get _info => _information ?? ConsentInformation.instance;

  /// Quando foi a última atualização bem-sucedida (há um gateway só por processo do app).
  DateTime? _updatedAt;

  /// A atualização em voo, do vídeo ou do Perfil: quem chegar enquanto isso espera a mesma.
  Future<bool>? _inFlight;

  @override
  Future<AdConsentState> gather() async {
    // 1. Atualiza as informações. Falha de rede aqui não bloqueia por si: vale o `canRequestAds`
    //    guardado da sessão anterior (recomendação do Google), e o formulário não é tentado.
    var updated = false;
    try {
      updated = await _requestUpdate();
      if (!_isOpen()) return AdConsentState.denied;
      // 2. O formulário, só se o Google exigir (EEA/Reino Unido, e onde o PO configurar no AdMob).
      if (updated) {
        final dismissed = Completer<void>();
        unawaited(
          ConsentForm.loadAndShowConsentFormIfRequired((FormError? _) {
            if (!dismissed.isCompleted) dismissed.complete();
          }).catchError((Object _) {
            if (!dismissed.isCompleted) dismissed.complete();
          }),
        );
        await dismissed.future;
      }
    } on Object {
      // cai no estado guardado, abaixo
    }
    // 3. O estado final. Qualquer erro de plataforma: falha fechada.
    try {
      final can = await _info.canRequestAds();
      final status = _status(await _info.getConsentStatus());
      return AdConsentState(canRequestAds: can, status: status);
    } on Object {
      return AdConsentState.denied;
    }
  }

  /// Nunca duas atualizações ao mesmo tempo (P-272, SEC-R147-02). Terminada (ou vencido o prazo de
  /// resposta), a próxima chamada pede uma nova.
  Future<bool> _requestUpdate() =>
      _inFlight ??= _sendUpdate().whenComplete(() => _inFlight = null);

  /// `false` se nunca deu certo, se passou [kConsentInfoTtl] ou se o relógio voltou para trás.
  bool get _isFresh {
    final at = _updatedAt;
    if (at == null) return false;
    final age = _now().difference(at);
    return !age.isNegative && age < kConsentInfoTtl;
  }

  Future<bool> _sendUpdate() {
    final done = Completer<bool>();
    final debug = umpDebugConfig(flavor: _flavor);
    final params = ConsentRequestParameters(
      // O app é 18+ (`docs/release/termos.md`): não é direcionado a menores.
      tagForUnderAgeOfConsent: false,
      consentDebugSettings: debug == null
          ? null
          : ConsentDebugSettings(
              debugGeography: debug.geography == 'eea'
                  ? DebugGeography.debugGeographyEea
                  : DebugGeography.debugGeographyOther,
              testIdentifiers: <String>[debug.device],
            ),
    );
    _info.requestConsentInfoUpdate(
      params,
      () {
        _updatedAt = _now();
        if (!done.isCompleted) done.complete(true);
      },
      (FormError _) {
        if (!done.isCompleted) done.complete(false);
      },
    );
    // Sem resposta do SDK: não prende o toque do jogador para sempre.
    return done.future.timeout(_updateTimeout, onTimeout: () => false);
  }

  static AdConsentStatus _status(ConsentStatus s) => switch (s) {
        ConsentStatus.obtained => AdConsentStatus.obtained,
        ConsentStatus.notRequired => AdConsentStatus.notRequired,
        ConsentStatus.required => AdConsentStatus.required,
        ConsentStatus.unknown => AdConsentStatus.unknown,
      };

  @override
  Future<bool> privacyOptionsRequired() async {
    // O Google só garante o requisito depois de atualizar as informações na sessão (SEC-R132-02).
    // Só a atualização: o formulário de consentimento fica para o `gather()`, no toque num vídeo.
    // Para o Perfil, uma atualização bem-sucedida vale por [kConsentInfoTtl] (P-249, P-272); se
    // falhar, a próxima abertura tenta de novo.
    try {
      if (!_isFresh) await _requestUpdate();
    } on Object {
      // vale o valor que o SDK guardou, lido abaixo
    }
    try {
      return await _info.getPrivacyOptionsRequirementStatus() ==
          PrivacyOptionsRequirementStatus.required;
    } on Object {
      return false;
    }
  }

  @override
  Future<void> showPrivacyOptions() async {
    final dismissed = Completer<void>();
    try {
      unawaited(
        ConsentForm.showPrivacyOptionsForm((FormError? _) {
          if (!dismissed.isCompleted) dismissed.complete();
        }).catchError((Object _) {
          if (!dismissed.isCompleted) dismissed.complete();
        }),
      );
      await dismissed.future;
    } on Object {
      // sem formulário: nada a fazer
    }
  }
}
