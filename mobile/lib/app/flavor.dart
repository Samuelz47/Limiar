/// Nome do flavor vindo do build (`--dart-define=FLAVOR=<dev|staging|prod>`).
const String _kFlavorDefine =
    String.fromEnvironment('FLAVOR', defaultValue: 'dev');

/// JWT de tester (`--dart-define=ACCESS_TOKEN=<jwt>`, emitido pela ferramenta da M3-T16).
///
/// Resolvido em tempo de compilação: num build `prod` a constante é vazia, então o token nem entra
/// no binário, mesmo que alguém passe o `--dart-define` por engano. Nunca versionar um token.
const String _kDefinedAccessToken =
    _kFlavorDefine == 'prod' ? '' : String.fromEnvironment('ACCESS_TOKEN');

/// Ambiente do app, escolhido em tempo de build com `--dart-define=FLAVOR=<dev|staging|prod>`.
enum Flavor {
  dev,
  staging,
  prod;

  static Flavor parse(String value) => Flavor.values.firstWhere(
        (f) => f.name == value,
        orElse: () => Flavor.dev,
      );

  static final Flavor current = Flavor.parse(_kFlavorDefine);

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

  /// JWT de tester deste flavor, ou `null`. Só `dev` e `staging` leem `ACCESS_TOKEN` (D-038);
  /// o `prod` sempre ignora (a auth de verdade é a do M4).
  String? get accessToken => accessTokenFrom(_kDefinedAccessToken);

  /// Regra de [accessToken] sobre um valor cru (testável sem `--dart-define`).
  String? accessTokenFrom(String raw) {
    if (this == Flavor.prod) return null;
    final token = raw.trim();
    return token.isEmpty ? null : token;
  }
}
