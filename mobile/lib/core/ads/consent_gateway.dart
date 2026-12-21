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

class UmpConsentGateway implements AdConsentGateway {
  UmpConsentGateway({
    Flavor? flavor,
    ConsentInformation? information,
    Duration updateTimeout = const Duration(seconds: 20),
  })  : _flavor = flavor ?? Flavor.current,
        _information = information,
        _updateTimeout = updateTimeout;

  final Flavor _flavor;
  final ConsentInformation? _information;
  final Duration _updateTimeout;

  ConsentInformation get _info => _information ?? ConsentInformation.instance;

  /// Já houve uma atualização bem-sucedida nesta sessão do app (há um gateway só por sessão).
  bool _updated = false;

  /// A atualização que o Perfil pediu e ainda não voltou: reabrir a tela não dispara outra.
  Future<bool>? _profileUpdate;

  @override
  Future<AdConsentState> gather() async {
    // 1. Atualiza as informações. Falha de rede aqui não bloqueia por si: vale o `canRequestAds`
    //    guardado da sessão anterior (recomendação do Google), e o formulário não é tentado.
    var updated = false;
    try {
      updated = await _requestUpdate();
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

  Future<bool> _requestUpdate() {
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
        _updated = true;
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
    // Para o Perfil basta uma atualização bem-sucedida por sessão (P-249); se falhar, a próxima
    // abertura tenta de novo.
    try {
      if (!_updated) {
        await (_profileUpdate ??=
            _requestUpdate().whenComplete(() => _profileUpdate = null));
      }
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
