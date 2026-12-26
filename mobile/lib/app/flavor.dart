/// Nome do flavor vindo do build (`--dart-define=FLAVOR=<dev|staging|prod>`). Sem `FLAVOR`, é `dev`
/// (`flutter run` e `flutter test` locais); qualquer outro valor **não compila** (P-27, SEC-T16-04).
const String _kFlavorDefine =
    String.fromEnvironment('FLAVOR', defaultValue: 'dev');

const bool _kFlavorKnown = _kFlavorDefine == 'dev' ||
    _kFlavorDefine == 'staging' ||
    _kFlavorDefine == 'prod';

/// Erro de **compilação** quando `FLAVOR` é desconhecido (`Prod`, `production`, vazio…): a divisão
/// constante por zero derruba a avaliação da constante em qualquer modo (um `assert` constante
/// só vale com asserts ligados, e o release os desliga).
const int _kFlavorGuard = _kFlavorKnown ? 0 : 1 ~/ 0;

/// JWT de tester (`--dart-define=ACCESS_TOKEN=<jwt>`, emitido pela ferramenta da M3-T16).
///
/// Só o flavor `dev` o lê (P-27): a conta de verdade é a guest (M4-T4). Resolvido em tempo de
/// compilação, então `staging` e `prod` nem levam o token no binário, mesmo com o `--dart-define`
/// por engano. Nunca versionar um token.
const String _kDefinedAccessToken =
    _kFlavorDefine == 'dev' ? String.fromEnvironment('ACCESS_TOKEN') : '';

/// Sinal de idade falso (`--dart-define=AGE_SIGNAL_FAKE=adult|minor|none`, `docs/05` §4.9.4), para
/// testar sem loja em `dev` e `staging`. Resolvido em tempo de compilação: o `prod` nem leva o valor
/// no binário.
const String _kDefinedAgeSignal =
    _kFlavorDefine == 'prod' ? '' : String.fromEnvironment('AGE_SIGNAL_FAKE');

/// Ambiente do app, escolhido em tempo de build com `--dart-define=FLAVOR=<dev|staging|prod>`.
enum Flavor {
  dev,
  staging,
  prod;

  /// Nome → flavor. Nome desconhecido é erro: nada de cair em `dev` e manter o token de tester.
  static Flavor parse(String value) => Flavor.values.firstWhere(
        (f) => f.name == value,
        orElse: () => throw ArgumentError.value(
          value,
          'FLAVOR',
          'esperado dev, staging ou prod',
        ),
      );

  // `_kFlavorGuard == 0` só existe para a constante ser avaliada (e falhar o build) neste caminho.
  static final Flavor current =
      _kFlavorGuard == 0 ? Flavor.parse(_kFlavorDefine) : Flavor.dev;

  /// Base do servidor. Pode ser sobrescrita com `--dart-define=SERVER_URL=...`.
  /// Vazia quando o ambiente ainda nao tem endereco definido.
  String get serverUrl {
    const override = String.fromEnvironment('SERVER_URL');
    if (override.isNotEmpty) return override;
    switch (this) {
      case Flavor.staging:
        return 'https://staging.limiar.mastsoft.tech';
      case Flavor.dev:
      case Flavor.prod:
        return '';
    }
  }

  /// Endpoint do hub da mesa com a versão do protocolo (docs/03 §3.1), ou `null` sem servidor.
  /// O `access_token` não entra aqui: o transporte o acrescenta na conexão.
  Uri? hubUri(int protocolVersion) {
    final base = serverUrl;
    if (base.isEmpty) return null;
    final root = Uri.parse(base.endsWith('/') ? base : '$base/');
    return root.resolve('hubs/table').replace(
      queryParameters: <String, String>{'pv': '$protocolVersion'},
    );
  }

  /// JWT de tester, ou `null`. **Só `dev`** lê `ACCESS_TOKEN` (D-038, P-27): `staging` e `prod` usam
  /// a conta guest do servidor (M4-T4). Para testar contra o staging com token: `FLAVOR=dev` e
  /// `SERVER_URL=https://staging…` (`infra/README.md`).
  String? get accessToken => accessTokenFrom(_kDefinedAccessToken);

  /// `adult`, `minor` ou `none` fixo, ou `null` para perguntar à loja. Nunca em `prod`.
  String? get ageSignalFake => ageSignalFakeFrom(_kDefinedAgeSignal);

  /// Regra de [ageSignalFake] sobre um valor cru. Valor desconhecido é erro, para um teste de staging
  /// não achar que está com o sinal falso.
  String? ageSignalFakeFrom(String raw) {
    if (this == Flavor.prod || raw.isEmpty) return null;
    if (raw == 'adult' || raw == 'minor' || raw == 'none') return raw;
    throw ArgumentError.value(
      raw,
      'AGE_SIGNAL_FAKE',
      'esperado adult, minor ou none',
    );
  }

  /// Regra de [accessToken] sobre um valor cru (testável sem `--dart-define`).
  String? accessTokenFrom(String raw) {
    if (this != Flavor.dev) return null;
    final token = raw.trim();
    return token.isEmpty ? null : token;
  }
}
