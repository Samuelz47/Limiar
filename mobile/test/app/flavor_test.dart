import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/contracts/contracts.dart';

/// D-038 (docs/06 M3-T4): o JWT de tester vem de `--dart-define=ACCESS_TOKEN` e só `dev` e
/// `staging` o leem; o `prod` o ignora.
void main() {
  const jwt = 'eyJhbGciOiJIUzI1NiJ9.e30.assinatura-de-teste';

  group('ACCESS_TOKEN', () {
    test('prod ignora o token', () {
      expect(Flavor.prod.accessTokenFrom(jwt), isNull);
      expect(Flavor.prod.accessToken, isNull);
    });

    test('dev e staging leem o token', () {
      expect(Flavor.dev.accessTokenFrom(jwt), jwt);
      expect(Flavor.staging.accessTokenFrom(jwt), jwt);
    });

    test('vazio ou só espaços vale ausente; espaços nas pontas saem', () {
      expect(Flavor.dev.accessTokenFrom(''), isNull);
      expect(Flavor.staging.accessTokenFrom('  '), isNull);
      expect(Flavor.staging.accessTokenFrom(' $jwt\n'), jwt);
    });

    test('build prod nunca expõe token, com qualquer --dart-define', () {
      // `flutter test --dart-define=FLAVOR=prod --dart-define=ACCESS_TOKEN=x` também passa aqui.
      if (Flavor.current == Flavor.prod) {
        expect(Flavor.current.accessToken, isNull);
        expect(Flavor.dev.accessToken, isNull, reason: 'nem entra no binário');
      }
    });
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
}
