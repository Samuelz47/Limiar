/// Ambiente do app, escolhido em tempo de build com `--dart-define=FLAVOR=<dev|staging|prod>`.
enum Flavor {
  dev,
  staging,
  prod;

  static Flavor parse(String value) => Flavor.values.firstWhere(
        (f) => f.name == value,
        orElse: () => Flavor.dev,
      );

  static final Flavor current = Flavor.parse(
    const String.fromEnvironment('FLAVOR', defaultValue: 'dev'),
  );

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
}
