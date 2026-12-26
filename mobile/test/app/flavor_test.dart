import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/contracts/contracts.dart';

/// D-038 / P-27 (docs/06 M3-T4, M4-T4): o JWT de tester vem de `--dart-define=ACCESS_TOKEN` e **só
/// o `dev`** o lê; `staging` e `prod` usam a conta guest e ignoram o token. `FLAVOR` desconhecido não
/// compila (testado à mão e por `tools/check_release_defines.sh`).
void main() {
  const jwt = 'eyJhbGciOiJIUzI1NiJ9.e30.assinatura-de-teste';

  group('ACCESS_TOKEN', () {
    test('prod e staging ignoram o token', () {
      expect(Flavor.prod.accessTokenFrom(jwt), isNull);
      expect(Flavor.prod.accessToken, isNull);
      expect(Flavor.staging.accessTokenFrom(jwt), isNull);
      expect(Flavor.staging.accessToken, isNull);
    });

    test('só o dev lê o token', () {
      expect(Flavor.dev.accessTokenFrom(jwt), jwt);
    });

    test('vazio ou só espaços vale ausente; espaços nas pontas saem', () {
      expect(Flavor.dev.accessTokenFrom(''), isNull);
      expect(Flavor.dev.accessTokenFrom('  '), isNull);
      expect(Flavor.dev.accessTokenFrom(' $jwt\n'), jwt);
    });

    test(
      'build que não é dev nunca expõe token, com qualquer --dart-define',
      () {
        // `flutter test --dart-define=FLAVOR=staging --dart-define=ACCESS_TOKEN=x` também passa aqui:
        // a constante só lê o ACCESS_TOKEN quando FLAVOR=dev, então o token nem entra no binário.
        if (Flavor.current != Flavor.dev) {
          for (final f in Flavor.values) {
            expect(f.accessToken, isNull, reason: 'nem entra no binário');
          }
        }
      },
    );
  });

  group('hubUri', () {
    test('staging aponta para /hubs/table com pv e sem token na URL', () {
      final uri = Flavor.staging.hubUri(kProtocolVersion);
      expect(
        uri.toString(),
        'https://staging.limiar.mastsoft.tech/hubs/table?pv=$kProtocolVersion',
      );
      expect(uri!.queryParameters.containsKey('access_token'), isFalse);
    });

    test('sem servidor definido devolve null', () {
      expect(Flavor.prod.hubUri(kProtocolVersion), isNull);
    });
  });

  group('FLAVOR', () {
    test('parse aceita só dev, staging e prod; o resto é erro (nada de cair em dev)', () {
      expect(Flavor.parse('dev'), Flavor.dev);
      expect(Flavor.parse('staging'), Flavor.staging);
      expect(Flavor.parse('prod'), Flavor.prod);
      for (final bad in <String>[
        'Prod',
        'production',
        'PROD',
        '',
        ' prod',
        'xyz',
      ]) {
        expect(() => Flavor.parse(bad), throwsArgumentError, reason: "'$bad'");
      }
    });
  });
}
