/// Leitura estrita de JSON para os DTOs gerados (`contracts.g.dart`).
///
/// Payload que não bate com o contrato vira [ContractFormatException] com o nome do campo,
/// nunca um `TypeError` solto: o `HubClient` (M3-T4) trata como evento inválido e faz `Resync`.
library;

/// Valor do fio que não bate com o contrato (campo ausente, tipo errado, enum desconhecido).
class ContractFormatException implements FormatException {
  ContractFormatException(this.message, [this.source, this.offset]);

  @override
  final String message;

  @override
  final dynamic source;

  @override
  final int? offset;

  @override
  String toString() => 'ContractFormatException: $message';
}

int asInt(Object? v) {
  if (v is int) return v;
  throw ContractFormatException('esperava int, veio ${_describe(v)}');
}

double asDouble(Object? v) {
  if (v is num) return v.toDouble();
  throw ContractFormatException('esperava número, veio ${_describe(v)}');
}

bool asBool(Object? v) {
  if (v is bool) return v;
  throw ContractFormatException('esperava bool, veio ${_describe(v)}');
}

String asString(Object? v) {
  if (v is String) return v;
  throw ContractFormatException('esperava string, veio ${_describe(v)}');
}

Map<String, dynamic> asMap(Object? v) {
  if (v is Map<String, dynamic>) return v;
  throw ContractFormatException('esperava objeto, veio ${_describe(v)}');
}

/// Converte uma lista JSON elemento a elemento.
List<T> Function(Object?) asList<T>(T Function(Object?) element) {
  return (Object? v) {
    if (v is! List<dynamic>) {
      throw ContractFormatException('esperava lista, veio ${_describe(v)}');
    }
    return <T>[for (final e in v) element(e)];
  };
}

/// Campo obrigatório e não nulo.
T reqField<T>(
  Map<String, dynamic> json,
  String key,
  T Function(Object?) convert,
) {
  final value = json[key];
  if (value == null) {
    throw ContractFormatException(
      json.containsKey(key) ? 'campo "$key" é nulo' : 'campo "$key" ausente',
    );
  }
  try {
    return convert(value);
  } on ContractFormatException catch (e) {
    throw ContractFormatException('campo "$key": ${e.message}');
  }
}

/// Campo opcional ou anulável: ausente e `null` valem `null`.
T? optField<T>(
  Map<String, dynamic> json,
  String key,
  T Function(Object?) convert,
) {
  final value = json[key];
  if (value == null) return null;
  try {
    return convert(value);
  } on ContractFormatException catch (e) {
    throw ContractFormatException('campo "$key": ${e.message}');
  }
}

/// Igualdade profunda de listas; o resto cai no `==` do valor.
bool deepEquals(Object? a, Object? b) {
  if (identical(a, b)) return true;
  if (a is List<dynamic> && b is List<dynamic>) {
    if (a.length != b.length) return false;
    for (var i = 0; i < a.length; i++) {
      if (!deepEquals(a[i], b[i])) return false;
    }
    return true;
  }
  if (a is Map<dynamic, dynamic> && b is Map<dynamic, dynamic>) {
    if (a.length != b.length) return false;
    for (final key in a.keys) {
      if (!b.containsKey(key) || !deepEquals(a[key], b[key])) return false;
    }
    return true;
  }
  return a == b;
}

int deepHash(Object? v) {
  if (v is List<dynamic>) return Object.hashAll(v.map(deepHash));
  if (v is Map<dynamic, dynamic>) {
    return Object.hashAllUnordered(
      v.entries.map((e) => Object.hash(e.key, deepHash(e.value))),
    );
  }
  return v.hashCode;
}

String _describe(Object? v) => v == null ? 'null' : v.runtimeType.toString();
