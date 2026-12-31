import 'dart:async';

import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/push/push_platform.dart';
import 'package:limiar/core/social/account_scope.dart';

import 'auth_fakes.dart';

const int _far = 5000000000000;

/// REST falso: responde por fila (`METHOD caminho`), senão pelo padrão da rota.
class ScriptedRest implements RestClient {
  final List<RestRequest> requests = [];
  final Map<String, List<FutureOr<RestResponse>>> script = {};
  final Map<String, RestResponse> defaults = {
    'GET /api/invites': const RestResponse(200, <Object?>[]),
  };

  void on(String route, FutureOr<RestResponse> response) =>
      script.putIfAbsent(route, () => []).add(response);

  List<String> get calls => [for (final r in requests) '${r.method} ${r.path}'];

  Iterable<RestRequest> to(String route) =>
      requests.where((r) => '${r.method} ${r.path}' == route);

  @override
  Future<RestResponse> send(RestRequest request) async {
    requests.add(request);
    final route = '${request.method} ${request.path}';
    final queue = script[route];
    if (queue != null && queue.isNotEmpty) {
      final response = await queue.removeAt(0);
      if (identical(response, noNetwork)) {
        throw const RestNetworkException('sem rede');
      }
      return response;
    }
    return defaults[route] ?? (throw StateError('rota sem resposta: $route'));
  }
}

/// Resposta de script que vira falha de rede.
const RestResponse noNetwork = RestResponse(0, null);

RestResponse refusal(int status, String code) => RestResponse(status, {
  'error': {'code': code},
});

/// Conta de verdade ([AuthSession]) sobre servidor e cofre falsos.
class AccountRig {
  AccountRig() {
    age = AgeController(source: const FixedAgeSignalSource(AgeSignal.adult));
    session = AuthSession(
      api: FakeAuthApi(),
      store: tokens,
      platform: 'android',
      appVersion: '1',
      isOpen: () => age.entered,
    );
    scope = AccountScope(session: session, age: age, rest: rest);
  }

  final ScriptedRest rest = ScriptedRest();
  final MemoryTokenStore tokens = MemoryTokenStore(
    tokens: fakeTokens(1, expiresAt: _far),
  );
  late final AgeController age;
  late final AuthSession session;
  late final AccountScope scope;

  Future<void> enter() async {
    age.start();
    await pump();
    await session.accessToken();
    await pump();
  }

  Future<void> switchAccount() async {
    await session.switchTo(
      session.userId!,
      (_, _) async => fakeTokens(2, userId: 'user-2', expiresAt: _far),
    );
    await pump();
  }

  void dispose() {
    session.dispose();
    age.dispose();
  }
}

Future<void> pump() async {
  for (var i = 0; i < 30; i++) {
    await Future<void>.delayed(Duration.zero);
  }
}

class FakePushPlatform implements PushPlatform {
  final List<String> calls = [];
  void Function(PushEvent)? listener;
  PushPermission current = PushPermission.notDetermined;
  PushPermission answer = PushPermission.granted;
  String? deviceToken = 'token-1';
  bool canDelete = true;
  Object? tap;

  @override
  void listen(void Function(PushEvent event)? onEvent) => listener = onEvent;

  @override
  Future<PushPermission> permission() async {
    calls.add('permission');
    return current;
  }

  @override
  Future<PushPermission> requestPermission() async {
    calls.add('request');
    return current = answer;
  }

  @override
  Future<bool> openSettings() async {
    calls.add('settings');
    return true;
  }

  @override
  Future<PushDeviceToken?> token() async {
    calls.add('token');
    return PushDeviceToken.parse({
      'token': deviceToken,
      'environment': 'production',
    });
  }

  @override
  Future<bool> deleteToken() async {
    calls.add('delete');
    return canDelete;
  }

  @override
  Future<Object?> takeTap() async {
    final taken = tap;
    tap = null;
    return taken;
  }
}
