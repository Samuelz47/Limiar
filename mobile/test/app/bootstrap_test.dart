import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/bootstrap.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/core/purchases/billing_gateway.dart';

import '../support/auth_fakes.dart';

void main() {
  test('sem servidor definido (prod ainda sem endereço): nada é criado', () {
    final services = buildServices(Flavor.prod, store: MemoryTokenStore());
    expect(services.hub, isNull);
    expect(services.auth, isNull);
    expect(services.social, isNull);
  });

  test('social (S1-T8): só com servidor e conta guest', () {
    final services = buildServices(Flavor.staging, store: MemoryTokenStore());
    expect(services.social!.session, same(services.auth));
    expect(services.social!.age, same(services.age));
    expect(
      buildServices(Flavor.prod, store: MemoryTokenStore()).social,
      isNull,
    );
  });

  test('staging: hub com conta guest, sem token fixo', () {
    final services = buildServices(
      Flavor.staging,
      store: MemoryTokenStore(),
      platform: 'ios',
    );
    expect(services.hub, isNotNull);
    expect(services.auth, isNotNull);
    expect(services.auth!.platform, 'ios');
    expect(services.auth!.appVersion, kAppVersion);
  });

  test('token fixo (só dev em desenvolvimento): sem conta guest', () {
    // O flavor dev não tem servidor sem SERVER_URL; usa o staging só para ter um endereço no teste.
    final services = buildServices(
      Flavor.staging,
      fixedAccessToken: 'jwt-de-tester',
      store: MemoryTokenStore(),
    );
    expect(services.hub, isNotNull);
    expect(services.auth, isNull);
  });

  test(
    'compra de fichas: só com conta guest e fechada sem a idade (M4-T40)',
    () {
      final services = buildServices(
        Flavor.staging,
        store: MemoryTokenStore(),
        platform: 'ios',
      );
      expect(services.purchases, isNotNull);
      expect(services.purchases!.store, PurchaseStoreKind.apple);
      expect(services.purchases!.ageGate.cleared, isFalse);
      expect(
        buildServices(
          Flavor.staging,
          fixedAccessToken: 'jwt-de-tester',
          store: MemoryTokenStore(),
        ).purchases,
        isNull,
      );
      expect(
        buildServices(Flavor.prod, store: MemoryTokenStore()).purchases,
        isNull,
      );
    },
  );

  test('a versão informada no cadastro segue o pubspec e cabe no contrato (03 §3.7)', () {
    final pubspec = File('pubspec.yaml').readAsStringSync();
    final version = RegExp(
      r'^version:\s*(\S+)',
      multiLine: true,
    ).firstMatch(pubspec)!.group(1)!;
    expect(kAppVersion, version);
    expect(kAppVersion, matches(RegExp(r'^[0-9A-Za-z.+-]{1,32}$')));
  });
}
