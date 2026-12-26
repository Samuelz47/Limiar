/// Loja e rotas de conta falsas (M4-T34): nada de SDK nem de rede.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:limiar/core/auth/account_api.dart';
import 'package:limiar/core/auth/account_controller.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/auth_tokens.dart';
import 'package:limiar/core/auth/store_platform.dart';

import 'auth_fakes.dart';

class FakeStorePlatform implements StorePlatform {
  FakeStorePlatform({
    this.provider = StoreProvider.google,
    this.entry = StoreEntry.signedIn,
  });

  @override
  StoreProvider provider;

  /// Resposta da entrada automática.
  StoreEntry entry;

  /// Resposta do pedido pelo botão.
  StoreEntry afterSignIn = StoreEntry.signedIn;

  Map<String, Object>? proofValue = <String, Object>{'authCode': 'codigo-falso'};

  final List<String> calls = <String>[];

  @override
  Future<StoreEntry> signedIn() async {
    calls.add('signedIn');
    return entry;
  }

  @override
  Future<StoreEntry> signIn() async {
    calls.add('signIn');
    entry = afterSignIn;
    return afterSignIn;
  }

  @override
  Future<Map<String, Object>?> proof() async {
    calls.add('proof');
    return proofValue;
  }
}

/// Cada fila é consumida em ordem; vazia = a resposta de sucesso padrão.
class FakeAccountApi implements AccountApi {
  final List<String> calls = <String>[];
  final List<Object> storeScript = <Object>[];
  final List<Object?> linkScript = <Object?>[];
  final List<Object> switchScript = <Object>[];
  final List<Object> deleteScript = <Object>[];
  final List<Object> cancelScript = <Object>[];

  /// Se definido, o pedido de exclusão só responde quando for completado.
  Completer<void>? holdDelete;

  Map<String, Object>? lastProof;
  String? lastDeviceId;

  @override
  Future<StoreSession> storeSignIn({
    required StoreProvider provider,
    required String deviceId,
    required String platform,
    required String appVersion,
    required Map<String, Object> proof,
  }) async {
    calls.add('store:${provider.path}:$platform');
    lastProof = proof;
    lastDeviceId = deviceId;
    if (storeScript.isNotEmpty) {
      final item = storeScript.removeAt(0);
      if (item is AccountException) throw item;
      return item as StoreSession;
    }
    return StoreSession(
      fakeTokens(50, expiresAt: 5000000000000, userId: 'user-saved'),
      created: false,
    );
  }

  @override
  Future<LinkConflict?> link({
    required String access,
    required String refreshToken,
    required StoreProvider provider,
    required Map<String, Object> proof,
  }) async {
    calls.add('link:${provider.path}:$access:$refreshToken');
    lastProof = proof;
    if (linkScript.isEmpty) return null;
    final item = linkScript.removeAt(0);
    if (item is AccountException) throw item;
    return item as LinkConflict?;
  }

  @override
  Future<AuthTokens> switchAccount({
    required String access,
    required String refreshToken,
    required String ticket,
  }) async {
    calls.add('switch:$ticket:$refreshToken');
    if (switchScript.isNotEmpty) {
      final item = switchScript.removeAt(0);
      if (item is AccountException) throw item;
      return item as AuthTokens;
    }
    return fakeTokens(60, expiresAt: 5000000000000, userId: 'user-saved');
  }

  @override
  Future<DeletionReceipt> deleteAccount({
    required String access,
    required String refreshToken,
  }) async {
    calls.add('delete:$access:$refreshToken');
    final gate = holdDelete;
    if (gate != null) await gate.future;
    if (deleteScript.isNotEmpty) {
      final item = deleteScript.removeAt(0);
      if (item is AccountException) throw item;
      return item as DeletionReceipt;
    }
    return const DeletionReceipt(finished: true, backupUntil: 1800705600000);
  }

  @override
  Future<void> cancelDeletion(String access) async {
    calls.add('cancel:$access');
    if (cancelScript.isNotEmpty) {
      final item = cancelScript.removeAt(0);
      if (item is AccountException) throw item;
    }
  }
}

LinkConflict fakeConflict({bool currentLinked = false, int current = 2000}) =>
    LinkConflict(
      savedName: 'Audaz_Corvo_221',
      savedBalance: 5400,
      savedCreatedAt: 1796320800000,
      currentName: 'Feliz_Lobo_407',
      currentBalance: current,
      currentLinked: currentLinked,
      ticket: 'k_ticket',
    );

/// Sessão, rotas e loja falsas com um controlador por cima.
class AccountHarness {
  AccountHarness({
    StoreProvider provider = StoreProvider.google,
    StoreEntry entry = StoreEntry.signedIn,
    MemoryTokenStore? store,
    bool storedTokens = true,
    Future<bool> Function()? hasUndeliveredPurchase,
    ValueListenable<bool>? purchaseOpening,
  })  : platform = FakeStorePlatform(provider: provider, entry: entry),
        tokenStore = store ??
            MemoryTokenStore(
              tokens: storedTokens
                  ? fakeTokens(1, expiresAt: 5000000000000, userId: 'user-9')
                  : null,
            ) {
    session = AuthSession(
      api: authApi,
      store: tokenStore,
      platform: provider == StoreProvider.apple ? 'ios' : 'android',
      appVersion: '1',
      storePlatform: platform,
      accountApi: api,
    );
    account = AccountController(
      session: session,
      api: api,
      store: platform,
      onAccountChanged: () => accountChanges++,
      hasUndeliveredPurchase: hasUndeliveredPurchase,
      purchaseOpening: purchaseOpening,
    );
  }

  final FakeStorePlatform platform;
  final MemoryTokenStore tokenStore;
  final FakeAuthApi authApi = FakeAuthApi();
  final FakeAccountApi api = FakeAccountApi();
  late final AuthSession session;
  late final AccountController account;
  int accountChanges = 0;

  /// Carrega a sessão gravada (o que o app faz antes do `/api/me`).
  Future<void> load() async => session.accessToken();

  void applyMe({
    bool google = false,
    bool apple = false,
    int? scheduledFor,
    bool seated = false,
  }) =>
      account.applyMe(
        google: google,
        apple: apple,
        deletionScheduledFor: scheduledFor,
        seated: seated,
      );
}

extension ExpiredTokens on AuthTokens {
  /// O mesmo par com o access já vencido: a próxima abertura precisa renovar.
  AuthTokens copyExpired() => AuthTokens(
        userId: userId,
        accessToken: accessToken,
        accessExpiresAt: 0,
        refreshToken: refreshToken,
      );
}
