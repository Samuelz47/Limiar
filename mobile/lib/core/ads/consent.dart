/// Consentimento dos anúncios (M4-T28, D-096, P-170; `docs/05` §4.6): o contrato e a **regra** de
/// quando o pedido pode ser personalizado. Dart puro: quem fala com o UMP do Google é
/// `consent_gateway.dart`, e quem decide o que fazer com o resultado é o `RewardedService`.
///
/// Regra (`05` §4.6): **personalizado só com consentimento dado**. Sem anúncio nenhum se o Google
/// não liberar o pedido (`canRequestAds` falso).
library;

/// O estado do consentimento segundo o UMP (`ConsentStatus` do SDK, sem importar o SDK).
enum AdConsentStatus {
  /// O Google ainda não disse (ou o fluxo falhou).
  unknown,

  /// O consentimento é exigido e ainda não foi dado.
  required,

  /// O Google não exige consentimento nesta região (ex.: Brasil, por padrão).
  notRequired,

  /// O jogador respondeu ao formulário e deu o consentimento.
  obtained,
}

/// O resultado de um fluxo de consentimento.
final class AdConsentState {
  const AdConsentState({required this.canRequestAds, required this.status});

  /// Falha fechada: nada de anúncio (SDK ausente, erro de plataforma, formulário que não completou).
  static const AdConsentState denied =
      AdConsentState(canRequestAds: false, status: AdConsentStatus.unknown);

  /// `true` se o app já cumpriu o que o Google exige para pedir anúncios.
  final bool canRequestAds;

  final AdConsentStatus status;

  /// O pedido pode ser **personalizado** só quando o jogador consentiu. `notRequired` (região sem
  /// formulário) **não** vale como consentimento: a leitura conservadora da LGPD (`05` §4.6, P-206).
  bool get personalized => canRequestAds && status == AdConsentStatus.obtained;

  @override
  bool operator ==(Object other) =>
      other is AdConsentState &&
      other.canRequestAds == canRequestAds &&
      other.status == status;

  @override
  int get hashCode => Object.hash(canRequestAds, status);

  @override
  String toString() =>
      'AdConsentState(canRequestAds: $canRequestAds, status: ${status.name})';
}

/// Fronteira com o UMP. A única implementação de produção é a do `consent_gateway.dart` (um dos dois
/// únicos arquivos do app que importam `google_mobile_ads`); os testes usam um falso.
abstract interface class AdConsentGateway {
  /// Atualiza as informações de consentimento, mostra o formulário **se** o Google exigir e devolve o
  /// estado final. Nunca lança: o que der errado vira [AdConsentState.denied] ou o que o SDK guardou.
  Future<AdConsentState> gather();

  /// `true` quando o Google exige um ponto de entrada permanente para rever a escolha (EEA/Reino
  /// Unido): o Perfil mostra `Privacidade dos anúncios` só então (`05` §4.6).
  Future<bool> privacyOptionsRequired();

  /// Abre o formulário de opções de privacidade do UMP.
  Future<void> showPrivacyOptions();
}
