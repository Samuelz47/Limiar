import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/social/social_api.dart';
import 'package:limiar/core/social/social_invites.dart';
import 'package:limiar/core/social/social_models.dart';
import 'package:limiar/core/social/social_store.dart';

import '../../support/auth_fakes.dart';

const _code = 'K7Q2M9XR4T';
const _newCode = 'A7Q2M9XR4T';
const _link = 'https://limiar.example/amigo#$_code';
const _accepted = RestResponse(202, {'status': 'pending'});

RestResponse _snapshot(
  String code, {
  bool hasOutgoing = false,
  bool hasIncoming = false,
}) => RestResponse(200, {
  'code': code,
  'friends': <Object>[],
  'incoming': <Object>[
    if (hasIncoming)
      {
        'requestId': 'incoming',
        'nickname': null,
        'similarToFriend': false,
        'createdAt': 1,
      },
  ],
  'outgoing': [
    if (hasOutgoing) {'requestId': 'r', 'createdAt': 1, 'expiresAt': 2},
  ],
  'blocked': <Object>[],
});

void main() {
  late _Rest rest;
  late FakeAuthApi auth;
  late MemoryTokenStore tokens;
  late AgeController age;
  late AuthSession session;
  late ProviderContainer container;
  late SocialStore store;

  SocialState current() => container.read(socialStoreProvider);

  setUp(() {
    rest = _Rest();
    auth = FakeAuthApi();
    tokens = MemoryTokenStore(tokens: fakeTokens(1, expiresAt: 5000000000000));
    age = AgeController(source: const FixedAgeSignalSource(AgeSignal.adult));
    session = AuthSession(
      api: auth,
      store: tokens,
      platform: 'android',
      appVersion: '1',
      isOpen: () => age.entered,
    );
    container = ProviderContainer(
      overrides: [
        socialServicesProvider.overrideWithValue(
          SocialServices(
            age: age,
            session: session,
            rest: rest,
            links: FriendInviteLinks('limiar.example'),
          ),
        ),
      ],
    );
    store = container.read(socialStoreProvider.notifier);
    addTearDown(() {
      container.dispose();
      session.dispose();
      age.dispose();
    });
  });

  Future<void> enter() async {
    age.start();
    await pumpEventQueue();
    await session.accessToken();
    expect(current().ready, isTrue);
  }

  Future<void> switchAccount() => session.switchTo(
    'user-1',
    (_, _) async => fakeTokens(2, userId: 'user-2', expiresAt: 5000000000000),
  );

  test('duplo toque envia um POST e só publica a lista confirmada', () async {
    await enter();
    final post = Completer<RestResponse>();
    final refresh = Completer<RestResponse>();
    rest.responses.addAll([_snapshot(_code), post.future, refresh.future]);
    await store.load();

    final first = store.request(_code);
    final second = store.request(_code);
    await pumpEventQueue();
    expect(await second, isNull);
    expect(current().busy, isTrue);
    expect(current().friends!.requireValue!.outgoing, isEmpty);
    expect(rest.requests.map((r) => r.method), ['GET', 'POST']);

    post.complete(_accepted);
    await pumpEventQueue();
    expect(current().friends!.isLoading, isTrue);
    expect(await store.request(_code), isNull);
    refresh.complete(_snapshot(_code, hasOutgoing: true));
    expect(await first, FriendRequestStatus.pending);
    expect(current().friends!.requireValue!.outgoing.single.requestId, 'r');
    expect(current().busy, isFalse);
    expect(rest.requests.map((r) => r.method), ['GET', 'POST', 'GET']);
    expect(tokens.log, ['readTokens']);
  });

  test(
    'troca limpa nick, erro, lista e convite; resposta antiga não reaparece',
    () async {
      await enter();
      final oldRead = Completer<RestResponse>();
      final newRead = Completer<RestResponse>();
      rest.responses.addAll([
        _snapshot(_code),
        const RestResponse(200, {'userId': 'user-1', 'nickname': 'Corvo'}),
        const RestResponse(409, {
          'error': {'code': 'SELF'},
        }),
        oldRead.future,
        newRead.future,
      ]);
      await store.load();
      await store.loadNickname();
      expect(current().nickname!.requireValue.nickname, 'Corvo');
      await store.request(_code);
      expect(current().actionError!.failure, SocialFailure.self);
      expect(store.receiveLink(_link), isTrue);
      final invite = current().pendingInvite!;

      final old = store.refresh();
      await pumpEventQueue();
      await switchAccount();
      expect(current().friends, isNull);
      expect(current().nickname, isNull);
      expect(current().pendingInvite, isNull);
      expect(current().actionError, isNull);
      expect(current().busy, isFalse);
      expect(await store.confirmInvite(invite), isNull);

      final currentLoad = store.load();
      await pumpEventQueue();
      oldRead.complete(_snapshot(_code, hasOutgoing: true));
      await old;
      expect(current().busy, isTrue);
      expect(current().friends, isNull);
      newRead.complete(_snapshot(_newCode));
      await currentLoad;
      expect(current().friends!.requireValue!.code, _newCode);
      expect(rest.requests.map((r) => r.bearer), [
        'access-1',
        'access-1',
        'access-1',
        'access-1',
        'access-2',
      ]);
    },
  );

  for (final (status, response) in [
    (202, _accepted),
    (401, const RestResponse(401, null)),
  ]) {
    test(
      'POST $status atrasado não repete nem atualiza a conta nova',
      () async {
        await enter();
        final delayed = Completer<RestResponse>();
        rest.responses.add(delayed.future);
        final request = store.request(_code);
        await pumpEventQueue();
        await switchAccount();
        delayed.complete(response);
        expect(await request, isNull);
        expect(rest.requests.single.bearer, 'access-1');
        expect(auth.calls, isEmpty);
        expect(current().actionError, isNull);
        expect(current().friends, isNull);
      },
    );
  }

  test(
    '404 na lista indica indisponibilidade sem erro e permite reler',
    () async {
      await enter();
      rest.responses.addAll([const RestResponse(404, null), _snapshot(_code)]);
      await store.load();
      expect(current().unavailable, isTrue);
      expect(current().friends!.hasError, isFalse);
      expect(current().actionError, isNull);
      expect(await store.request(_code), isNull);
      expect(rest.requests, hasLength(1));
      await store.refresh();
      expect(current().unavailable, isFalse);
      expect(current().friends!.requireValue!.code, _code);
    },
  );

  test(
    'convite da abertura espera idade, sessão e confirmação explícita',
    () async {
      expect(store.receiveLink(_link), isTrue);
      final invite = current().pendingInvite!;
      expect(current().canConfirmInvite, isFalse);
      expect(await store.confirmInvite(invite), isNull);
      age.start();
      await pumpEventQueue();
      expect(await store.confirmInvite(invite), isNull);
      await session.accessToken();
      expect(current().canConfirmInvite, isTrue);
      expect(rest.requests, isEmpty);

      rest.responses.addAll([_accepted, _snapshot(_code)]);
      expect(await store.confirmInvite(invite), FriendRequestStatus.pending);
      expect(current().pendingInvite, isNull);
      expect(rest.requests.first.body, {'code': _code});
    },
  );

  test('só a confirmação do convite exibido pode enviar o código', () async {
    await enter();
    expect(store.receiveLink(_link), isTrue);
    final replaced = current().pendingInvite!;
    expect(store.receiveLink('https://outro.example/amigo#$_code'), isFalse);
    expect(current().pendingInvite, same(replaced));
    expect(store.receiveLink('https://limiar.example/amigo#$_newCode'), isTrue);
    expect(await store.confirmInvite(replaced), isNull);
    store.dismissInvite(replaced);
    final shown = current().pendingInvite!;
    expect(rest.requests, isEmpty);
    rest.responses.addAll([_accepted, _snapshot(_code)]);
    expect(await store.confirmInvite(shown), FriendRequestStatus.pending);
    expect(rest.requests.first.body, {'code': _newCode});
  });

  test(
    'rotação relê a lista e recebe o descarte dos pedidos recebidos',
    () async {
      await enter();
      rest.responses.addAll([
        _snapshot(_code, hasIncoming: true, hasOutgoing: true),
        const RestResponse(200, {'code': _newCode}),
        _snapshot(_newCode, hasOutgoing: true),
      ]);
      await store.load();
      expect(current().friends!.requireValue!.incoming, hasLength(1));
      expect(await store.rotateCode(), _newCode);
      final updated = current().friends!.requireValue!;
      expect(updated.code, _newCode);
      expect(updated.incoming, isEmpty);
      expect(updated.outgoing.single.requestId, 'r');
      expect(rest.requests.map((r) => (r.method, r.path)), [
        ('GET', '/api/friends'),
        ('POST', '/api/friends/code/rotate'),
        ('GET', '/api/friends'),
      ]);
    },
  );

  test(
    'somente o servidor recusa um código trocado por outro válido',
    () async {
      await enter();
      expect(
        store.receiveLink('https://limiar.example/amigo#$_newCode'),
        isTrue,
      );
      expect(rest.requests, isEmpty);
      rest.responses.add(
        const RestResponse(404, {
          'error': {'code': 'FRIEND_CODE_INVALID'},
        }),
      );
      expect(await store.confirmInvite(current().pendingInvite!), isNull);
      expect(current().actionError!.failure, SocialFailure.friendCodeInvalid);
      expect(rest.requests.single.body, {'code': _newCode});
    },
  );

  test(
    'mutação confirmada continua sucesso com falha ao reler a lista',
    () async {
      await enter();
      rest.responses.addAll([
        _snapshot(_code),
        const RestResponse(200, {'code': _newCode}),
        const RestResponse(503, null),
      ]);
      await store.load();
      expect(await store.rotateCode(), _newCode);
      expect(
        current().friends!.error,
        isA<SocialException>().having(
          (error) => error.failure,
          'failure',
          SocialFailure.server,
        ),
      );
      expect(current().actionError, isNull);
    },
  );
}

class _Rest implements RestClient {
  final requests = <RestRequest>[];
  final responses = <FutureOr<RestResponse>>[];

  @override
  Future<RestResponse> send(RestRequest request) async {
    requests.add(request);
    return responses.removeAt(0);
  }
}
