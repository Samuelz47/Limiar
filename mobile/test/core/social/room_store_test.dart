import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/social/room_api.dart';
import 'package:limiar/core/social/room_links.dart';
import 'package:limiar/core/social/room_models.dart';
import 'package:limiar/core/social/room_store.dart';
import 'package:limiar/core/social/social_models.dart';

import '../../support/room_fakes.dart';

const _code = 'K7Q2M9XR4T';
const _link = 'https://limiar.example/sala#$_code';
const _room = '/api/rooms/private';
const _noContent = RestResponse(204, null);

Map<String, Object?> _json({
  String id = 'room',
  bool host = true,
  int version = 1,
  bool bots = false,
  bool canStart = false,
  int minHumans = 4,
  List<String> members = const ['m1'],
}) => {
  'roomId': id,
  'yourMemberId': host ? 'm1' : 'm2',
  'version': version,
  'refreshAfterMs': 5000,
  'blockedPresent': 0,
  'tier': 'rookie',
  'buyIn': 200,
  'link': null,
  'youAreHost': host,
  'fillWithBots': bots,
  'minHumans': minHumans,
  'canStart': canStart,
  'startBlockedReason': canStart ? null : 'NOT_AVAILABLE',
  'members': [
    for (final m in members)
      {
        'memberId': m,
        'nickname': 'Nick_$m',
        'avatarSku': null,
        'isHost': m == 'm1',
      },
  ],
  'expiresAt': 123,
};

const Map<String, Object?> _inviteJson = {
  'inviteId': 'i1',
  'hostNickname': 'Corvo',
  'avatarSku': 'avatar_owl',
  'fillWithBots': true,
  'expiresAt': 9,
};

void main() {
  late AccountRig rig;
  late ProviderContainer container;
  late RoomStore store;

  RoomState state() => container.read(roomStoreProvider);
  RoomFailure? failure() => state().actionError?.failure;

  setUp(() {
    rig = AccountRig();
    container = ProviderContainer(
      overrides: [
        roomServicesProvider.overrideWithValue(
          RoomServices(
            account: rig.scope,
            links: RoomInviteLinks('limiar.example'),
          ),
        ),
      ],
    );
    store = container.read(roomStoreProvider.notifier);
    addTearDown(() {
      container.dispose();
      rig.dispose();
    });
  });

  test('sem serviços, nada acontece', () async {
    final off = ProviderContainer();
    addTearDown(off.dispose);
    final notifier = off.read(roomStoreProvider.notifier);
    expect(notifier.receiveLink(_link), isFalse);
    expect(notifier.receiveCode(_code), isFalse);
    expect(await notifier.create(), isFalse);
    await notifier.refreshInvites();
    expect(off.read(roomStoreProvider).ready, isFalse);
  });

  test('antes da idade e da sessão nada vai ao servidor', () async {
    expect(store.receiveLink(_link), isTrue);
    expect(await store.confirmEntry(state().pendingEntry!), isFalse);
    expect(await store.create(), isFalse);
    await store.refreshInvites();
    expect(rig.rest.requests, isEmpty);
    await rig.enter();
    expect(state().canConfirmEntry, isTrue);
    expect(rig.rest.requests, isEmpty);
  });

  group('partida (S1-T7c)', () {
    Map<String, Object?> round({
      int version = 2,
      bool you = false,
      String id = 's1',
    }) => {
      ..._json(version: version),
      'phase': 'confirming',
      'start': {
        'startId': id,
        'deadline': 99,
        'youConfirmed': you,
        'confirmed': [if (you) 'm1'],
      },
      'match': null,
      'notice': null,
    };
    Map<String, Object?> notice(int version, {String code = 'X'}) => {
      ..._json(version: version),
      'phase': 'waiting',
      'notice': {'code': code, 'version': version, 'returned': 300},
    };
    const current = 'GET $_room/current';

    test('servidor sem os campos novos: tudo nulo', () async {
      final room = WaitingRoom.fromJson(_json());
      expect(
        (room.phase, room.start, room.match, room.notice),
        (null, null, null, null),
      );
      final later = WaitingRoom.fromJson({..._json(), 'phase': 'futura'});
      expect(later.phase, isNull);
    });

    test(
      'começar, confirmar e cancelar mandam só o que a pessoa viu',
      () async {
        await rig.enter();
        rig.rest
          ..on('POST $_room/start', RestResponse(200, round(you: true)))
          ..on('POST $_room/start/confirm', RestResponse(200, round(you: true)))
          ..on('POST $_room/start/cancel', _noContent)
          ..on(current, RestResponse(200, _json(version: 3)));
        expect(await store.startMatch(1), isTrue);
        expect(state().room!.value!.start!.confirmed, {'m1'});
        expect(await store.confirmStart('s1'), isTrue);
        expect(await store.cancelStart('s1'), isTrue);
        expect(state().room!.value!.start, isNull);
        expect(rig.rest.to('POST $_room/start').single.body, {'version': 1});
        for (final route in ['confirm', 'cancel']) {
          expect(rig.rest.to('POST $_room/start/$route').single.body, {
            'startId': 's1',
          });
        }
      },
    );

    test('recusas: as da sala releem, as da pessoa guardam o código', () async {
      await rig.enter();
      rig.rest.defaults[current] = RestResponse(200, _json(version: 5));
      for (final (status, code, expected, reads) in [
        (409, 'ROOM_CHANGED', RoomFailure.roomChanged, 1),
        (409, 'START_OVER', RoomFailure.roomChanged, 2),
        (409, 'NOT_ENOUGH_PEOPLE', RoomFailure.roomChanged, 3),
        (409, 'MATCH_IN_PROGRESS', RoomFailure.roomChanged, 4),
        (409, 'START_FAILED', RoomFailure.entryRefused, 4),
        (402, 'INSUFFICIENT_BALANCE', RoomFailure.entryRefused, 4),
        (403, 'ENTRY_NOT_ALLOWED', RoomFailure.entryRefused, 4),
        (403, 'STORE_ACCOUNT_REQUIRED', RoomFailure.entryRefused, 4),
        (409, 'CHIP_DEBT', RoomFailure.entryRefused, 4),
        (409, 'PRIVATE_LOSS_LIMIT', RoomFailure.entryRefused, 4),
        (503, 'NOT_AVAILABLE', RoomFailure.entryRefused, 4),
        (409, 'SEATED', RoomFailure.seated, 5),
        (503, 'ROOM_BUSY', RoomFailure.roomBusy, 5),
      ]) {
        rig.rest.on('POST $_room/start/confirm', refusal(status, code));
        expect(await store.confirmStart('s1'), isFalse, reason: code);
        expect(failure(), expected);
        expect(state().actionError!.refusal!.code, code);
        expect(rig.rest.to(current), hasLength(reads), reason: code);
      }
    });

    test('limite e horário chegam no aviso, na sala e na recusa', () async {
      const limit = {'limit': 1200, 'retryAt': 1798797600000};
      final room = WaitingRoom.fromJson({
        ..._json(),
        'phase': 'waiting',
        'yourEntry': {'code': 'PRIVATE_LOSS_LIMIT', ...limit},
        'notice': {'code': 'YOUR_LIMIT', 'version': 1, ...limit},
      });
      await rig.enter();
      rig.rest.on(
        'POST $_room/start/confirm',
        const RestResponse(409, {
          'error': {'code': 'PRIVATE_LOSS_LIMIT'},
          ...limit,
        }),
      );
      expect(await store.confirmStart('s1'), isFalse);
      for (final r in [
        room.yourEntry!,
        room.notice!,
        state().actionError!.refusal!,
      ]) {
        expect((r.limit, r.retryAt), (1200, 1798797600000), reason: r.code);
      }
      expect(WaitingRoom.fromJson(_json()).yourEntry, isNull);
    });

    test('cada versão de aviso sai uma vez, e a antiga não volta', () async {
      await rig.enter();
      Future<RoomNotice?> read(Map<String, Object?> json) async {
        rig.rest.on(current, RestResponse(200, json));
        await store.refresh();
        return store.takeNotice();
      }

      expect((await read(notice(4)))?.returned, 300);
      expect(await read(notice(4)), isNull);
      expect(await read(notice(3)), isNull); // versão antiga: descartada
      expect((await read(notice(6)))?.version, 6);
      // A volta da mesa esquece a sala, não o que já foi mostrado.
      store.forgetRoom();
      expect(state().room, isNull);
      expect(await read(notice(6)), isNull);
      expect((await read({...notice(1), 'roomId': 'outra'}))?.version, 1);
    });

    test('resposta atrasada não republica a sala depois de sentar', () async {
      await rig.enter();
      final late = Completer<RestResponse>();
      rig.rest.on('POST $_room/start/confirm', late.future);
      final done = store.confirmStart('s1');
      await pump();
      store.forgetRoom();
      late.complete(RestResponse(200, round(you: true)));
      expect(await done, isFalse);
      expect(state().room, isNull);
      expect(state().idle, isTrue);
    });

    test('LEFT_FOR_TABLE vem no 404 e some na leitura seguinte', () async {
      await rig.enter();
      rig.rest
        ..on(
          current,
          const RestResponse(404, {
            'error': {'code': 'NOT_FOUND', 'reason': 'LEFT_FOR_TABLE'},
          }),
        )
        ..on(current, refusal(404, 'NOT_FOUND'));
      await store.refresh();
      expect(state().goneReason, 'LEFT_FOR_TABLE');
      expect(state().confirmedOutside, isTrue);
      await store.refresh();
      expect(state().goneReason, isNull);
    });
  });

  test('sala: criar, opções, tirar, sair; regras vêm do servidor', () async {
    await rig.enter();
    rig.rest
      ..on('POST $_room', RestResponse(201, _json()))
      ..on(
        'POST $_room/options',
        RestResponse(
          200,
          _json(
            bots: true,
            minHumans: 7,
            version: 2,
            canStart: true,
            members: ['m1', 'm2'],
          ),
        ),
      )
      ..on('POST $_room/kick', _noContent)
      ..on('GET $_room/current', RestResponse(200, _json(version: 3)))
      ..on('POST $_room/leave', _noContent);
    expect(await store.create(), isTrue);
    expect(rig.rest.requests.last.body, {'fillWithBots': false});
    expect(state().room!.requireValue!.startBlockedReason, 'NOT_AVAILABLE');

    expect(await store.setFillWithBots(true), isTrue);
    final room = state().room!.requireValue!;
    expect((room.minHumans, room.canStart), (7, true));

    expect(await store.kick('m2'), isTrue);
    expect(rig.rest.to('POST $_room/kick').single.body, {'memberId': 'm2'});
    expect(state().room!.requireValue!.members.single.memberId, 'm1');
    expect(await store.leave(), isTrue);
    expect(state().room!.requireValue, isNull);
    // quem saiu ainda pode ser bloqueado ou denunciado
    expect(state().seenMembers.keys, ['m2']);
  });

  test(
    'link: criar, trocar, cancelar; some com a troca de anfitrião',
    () async {
      await rig.enter();
      rig.rest
        ..on('POST $_room', RestResponse(201, _json()))
        ..on(
          'POST $_room/link',
          const RestResponse(200, {'code': _code, 'expiresAt': 5}),
        )
        ..on(
          'POST $_room/link',
          const RestResponse(200, {'code': 'A7Q2M9XR4T', 'expiresAt': 6}),
        )
        ..on('POST $_room/link/cancel', _noContent)
        ..on(
          'POST $_room/link',
          const RestResponse(200, {'code': _code, 'expiresAt': 7}),
        )
        ..on(
          'GET $_room/current',
          RestResponse(200, {
            ..._json(version: 4),
            'link': {'code': _code, 'expiresAt': 7},
          }),
        )
        ..on(
          'GET $_room/current',
          RestResponse(200, _json(host: false, version: 5)),
        );
      await store.create();
      expect((await store.createLink())!.code, _code);
      await store.createLink();
      expect(state().link!.code, 'A7Q2M9XR4T');
      expect(await store.cancelLink(), isTrue);
      expect(state().link, isNull);
      await store.createLink();
      await store.refresh();
      expect(state().link, isNotNull);
      await store.refresh();
      expect(state().link, isNull);
    },
  );

  test('abrir link só prepara; entrar é uma confirmação, uma vez', () async {
    await rig.enter();
    expect(store.receiveLink('https://limiar.example/amigo#$_code'), isFalse);
    expect(store.receiveLink(_link), isTrue);
    await pump();
    expect(rig.rest.requests, isEmpty);

    final entry = state().pendingEntry! as RoomLinkEntry;
    final joined = Completer<RestResponse>();
    rig.rest
      ..on(
        'POST $_room/preview',
        const RestResponse(200, {
          'fillWithBots': true,
          'members': 3,
          'expiresAt': 8,
        }),
      )
      ..on('POST $_room/join', joined.future);
    await store.loadPreview(entry);
    expect(state().preview!.members, 3);
    expect(state().room, isNull);

    final first = store.confirmEntry(entry);
    expect(await store.confirmEntry(entry), isFalse);
    joined.complete(RestResponse(200, _json(host: false)));
    expect(await first, isTrue);
    expect(rig.rest.to('POST $_room/join').single.body, {
      'code': _code,
      'confirmBlocked': false,
    });
    expect(state().pendingEntry, isNull);
    expect(state().preview, isNull);
    expect(await store.confirmEntry(entry), isFalse);
  });

  test(
    'BLOCKED_PRESENT pede outra confirmação, só para a mesma entrada',
    () async {
      await rig.enter();
      store.receiveCode('k7q2m-9xr4t');
      final entry = state().pendingEntry!;
      expect(await store.confirmEntry(entry, confirmBlocked: true), isFalse);
      expect(rig.rest.requests, isEmpty);

      rig.rest.on('POST $_room/join', refusal(409, 'BLOCKED_PRESENT'));
      expect(await store.confirmEntry(entry), isFalse);
      expect(failure(), RoomFailure.blockedPresent);
      expect(state().needsBlockedConfirmation, isTrue);

      // outra entrada não herda a confirmação
      store.receiveLink(_link);
      expect(state().needsBlockedConfirmation, isFalse);
      final other = state().pendingEntry!;
      expect(await store.confirmEntry(other, confirmBlocked: true), isFalse);

      rig.rest
        ..on('POST $_room/join', refusal(409, 'BLOCKED_PRESENT'))
        ..on('POST $_room/join', RestResponse(200, _json(host: false)));
      await store.confirmEntry(other);
      expect(await store.confirmEntry(other, confirmBlocked: true), isTrue);
      expect((rig.rest.requests.last.body! as Map)['confirmBlocked'], isTrue);
    },
  );

  test('convites: listar, preparar sem aceitar, aceitar e recusar', () async {
    await rig.enter();
    rig.rest.on('GET /api/invites', const RestResponse(200, [_inviteJson]));
    await store.refreshInvites();
    final invite = state().invites!.requireValue!.single;
    expect(store.prepareInvite(invite), isTrue);
    await pump();
    expect(rig.rest.calls, ['GET /api/invites']);

    rig.rest
      ..on('POST /api/invites/accept', refusal(404, 'NOT_FOUND'))
      ..on('POST /api/invites/accept', RestResponse(200, _json(host: false)))
      ..on('POST /api/invites/decline', _noContent);
    expect(await store.confirmEntry(state().pendingEntry!), isFalse);
    expect(failure(), RoomFailure.notFound);
    expect(state().invites!.requireValue, isEmpty); // relidos
    expect(await store.confirmEntry(state().pendingEntry!), isTrue);
    expect(rig.rest.to('POST /api/invites/accept').last.body, {
      'inviteId': 'i1',
      'confirmBlocked': false,
    });
    expect(await store.declineInvite('i2'), isTrue);
    expect(rig.rest.to('POST /api/invites/decline').single.body, {
      'inviteId': 'i2',
    });
    rig.rest.on('GET /api/invites', const RestResponse(404, null));
    await store.refreshInvites();
    expect(state().invites!.requireValue, isNull); // desligado no servidor
  });

  test('leitura de convites não espera a sala e junta pedidos', () async {
    await rig.enter();
    final creating = Completer<RestResponse>();
    final reading = Completer<RestResponse>();
    rig.rest
      ..on('POST $_room', creating.future)
      ..on('GET /api/invites', reading.future);
    final create = store.create();
    await pump();
    final reads = [for (var i = 0; i < 4; i++) store.refreshInvites()];
    reading.complete(const RestResponse(200, [_inviteJson]));
    await Future.wait(reads);
    expect(rig.rest.to('GET /api/invites'), hasLength(2));
    expect(state().busy, isTrue);
    creating.complete(RestResponse(201, _json()));
    expect(await create, isTrue);
  });

  test(
    'convidar, silenciar, bloquear e denunciar: corpos do contrato',
    () async {
      await rig.enter();
      rig.rest
        ..on('POST $_room/invites', const RestResponse(202, {'status': 'sent'}))
        ..on('POST /api/friends/mute', _noContent)
        ..on('POST /api/friends/blocks', _noContent)
        ..on('POST /api/friends/reports', _noContent);
      expect(await store.inviteFriend('f1'), isTrue);
      expect(await store.setMuted('f1', muted: true), isTrue);
      expect(
        await store.blockMember('m2', report: SocialReportReason.harassment),
        isTrue,
      );
      expect(await store.reportMember('m3', SocialReportReason.other), isTrue);
      expect(rig.rest.requests.map((r) => r.body), [
        {'friendId': 'f1'},
        {'friendId': 'f1', 'muted': true},
        {'memberId': 'm2', 'report': 'harassment'},
        {'memberId': 'm3', 'reason': 'other'},
      ]);
    },
  );

  test('troca de conta descarta tudo, a resposta antiga e _shownNotice', () async {
    await rig.enter();
    rig.rest.on(
      'GET $_room/current',
      RestResponse(200, {
        ..._json(version: 3),
        'notice': {'code': 'START_EXPIRED', 'version': 3},
      }),
    );
    await store.refresh();
    expect(store.takeNotice()?.code, 'START_EXPIRED');
    expect(store.takeNotice(), isNull);

    final oldRoom = Completer<RestResponse>();
    final oldInvites = Completer<RestResponse>();
    rig.rest
      ..on('POST $_room', oldRoom.future)
      ..on('GET /api/invites', oldInvites.future);
    store.receiveLink(_link);
    final create = store.create();
    final read = store.refreshInvites();
    await pump();
    await rig.switchAccount();
    oldRoom.complete(RestResponse(201, _json()));
    oldInvites.complete(const RestResponse(200, [_inviteJson]));
    expect(await create, isFalse);
    await read;
    final now = state();
    expect(now.room, isNull);
    expect(now.invites, isNull);
    expect(now.pendingEntry, isNull);
    expect(now.busy, isFalse);
    expect(now.ready, isTrue);

    // APP-T7-02: aviso de mesma sala/versão volta a ser entregue após troca de conta.
    rig.rest.on(
      'GET $_room/current',
      RestResponse(200, {
        ..._json(version: 3),
        'notice': {'code': 'START_EXPIRED', 'version': 3},
      }),
    );
    await store.refresh();
    expect(store.takeNotice()?.code, 'START_EXPIRED');
  });

  test('ignora só versão menor na mesma sala', () async {
    await rig.enter();
    for (final version in [3, 2]) {
      rig.rest.on(
        'GET $_room/current',
        RestResponse(200, _json(version: version)),
      );
    }
    await store.refresh();
    final first = state().room;
    await store.refresh();
    expect(state().room, same(first));
    rig.rest.on('GET $_room/current', RestResponse(200, _json(id: 'outra')));
    await store.refresh();
    expect(state().room!.requireValue!.roomId, 'outra');
  });

  test('current antigo não desfaz troca de link com a mesma versão', () async {
    await rig.enter();
    final delayed = Completer<RestResponse>();
    rig.rest
      ..on('POST $_room', RestResponse(201, _json()))
      ..on('GET $_room/current', delayed.future)
      ..on(
        'POST $_room/link',
        const RestResponse(200, {'code': _code, 'expiresAt': 7}),
      )
      ..on('GET $_room/current', RestResponse(200, _json()));
    await store.create();
    final reading = store.refresh();
    await pump();
    expect(rig.rest.to('GET $_room/current'), hasLength(1));
    expect((await store.createLink())?.code, _code);
    delayed.complete(RestResponse(200, _json()));
    await reading;
    expect(state().link?.code, _code);
    expect(state().readError, isNull);
    // Uma leitura iniciada depois da ação pode informar que o link expirou.
    await store.refresh();
    expect(state().link, isNull);
  });

  test('só 404 NOT_FOUND confirma ausência em current', () async {
    await rig.enter();
    rig.rest
      ..on('GET $_room/current', RestResponse(200, _json()))
      ..on('GET $_room/current', refusal(404, 'OTHER'))
      ..on('GET $_room/current', const RestResponse(404, null))
      ..on('GET $_room/current', refusal(404, 'NOT_FOUND'));
    await store.refresh();
    await store.refresh();
    expect(state().readError?.failure, RoomFailure.server);
    expect(state().room!.requireValue, isNotNull);
    await store.refresh();
    expect(state().confirmedOutside, isFalse);
    expect(state().readError?.failure, RoomFailure.disabled);
    expect(state().invites!.requireValue, isNull);
    await store.refresh();
    expect(state().confirmedOutside, isTrue);
  });

  test('erros tipados; NOT_HOST relê a sala', () async {
    await rig.enter();
    for (final (status, code, expected) in [
      (409, 'ALREADY_IN_ROOM', RoomFailure.alreadyInRoom),
      (409, 'SEATED', RoomFailure.seated),
      (409, 'ROOM_FULL', RoomFailure.roomFull),
      (409, 'NICKNAME_REQUIRED', RoomFailure.nicknameRequired),
      (409, 'RULES_REQUIRED', RoomFailure.rulesRequired),
      (409, 'SAME_DEVICE', RoomFailure.sameDevice),
      (404, 'NOT_FOUND', RoomFailure.notFound),
      (429, 'RATE_LIMITED', RoomFailure.rateLimited),
      (400, 'INVALID_REQUEST', RoomFailure.invalidRequest),
      (503, 'ROOM_BUSY', RoomFailure.roomBusy),
      (503, 'ROOMS_FULL', RoomFailure.roomsFull),
      (500, 'X', RoomFailure.server),
    ]) {
      rig.rest.defaults['GET $_room/current'] = const RestResponse(404, null);
      rig.rest.on('POST $_room', refusal(status, code));
      expect(await store.create(), isFalse);
      expect(failure(), expected);
    }
    rig.rest
      ..on('POST $_room/options', refusal(409, 'NOT_HOST'))
      ..on('GET $_room/current', RestResponse(200, _json(host: false)));
    expect(await store.setFillWithBots(true), isFalse);
    expect(failure(), RoomFailure.notHost);
    expect(state().room!.requireValue!.youAreHost, isFalse);

    // APP-T7-07: 409 SEATED dentro de uma sala relê GET /current.
    rig.rest
      ..on('POST $_room/leave', refusal(409, 'SEATED'))
      ..on(
        'GET $_room/current',
        RestResponse(200, {
          ..._json(host: false, version: 2),
          'phase': 'playing',
          'match': {'tableId': 'tbl_p', 'seated': true},
        }),
      );
    expect(await store.leave(), isFalse);
    expect(failure(), RoomFailure.seated);
    expect(state().room!.requireValue!.match?.seated, isTrue);

    rig.rest.on('POST $_room', noNetwork);
    await store.create();
    expect(failure(), RoomFailure.network);
  });

  for (final (received, expected) in [
    (0, 2000),
    (1, 2000),
    (1 << 54, 60000),
    (86400000, 60000),
  ]) {
    test('SEC-S1-158: limita intervalo $received antes de Duration', () {
      final data = WaitingRoom.fromJson(_json()..['refreshAfterMs'] = received);
      expect(data.refreshAfterMs, expected);
    });
  }
  test(
    'SEC-S1-162: leitura atrasada depois de sair não restaura sala',
    () async {
      await rig.enter();
      final slow = Completer<RestResponse>();
      rig.rest
        ..on('POST $_room', RestResponse(201, _json()))
        ..on('GET $_room/current', slow.future)
        ..on('POST $_room/leave', _noContent);
      await store.create();
      final reading = store.refresh();
      await pump();
      expect(rig.rest.to('GET $_room/current'), hasLength(1));
      expect(await store.leave(), isTrue);
      slow.complete(RestResponse(200, _json()));
      await reading;
      expect(state().confirmedOutside, isTrue);
    },
  );
  test(
    'SEC-S1-162: participante descarta link e erros de current preservam sala',
    () async {
      await rig.enter();
      const route = 'GET $_room/current';
      rig.rest.on(
        route,
        RestResponse(
          200,
          _json(host: false)..['link'] = {'code': _code, 'expiresAt': 9},
        ),
      );
      await store.refresh();
      expect(state().room!.requireValue!.link, isNull);
      expect(state().link, isNull);
      final before = state().room;
      for (final (response, error) in [
        (refusal(503, 'ROOM_BUSY'), RoomFailure.roomBusy),
        (refusal(503, 'ROOMS_FULL'), RoomFailure.roomsFull),
        (const RestResponse(200, {'members': false}), RoomFailure.server),
      ]) {
        rig.rest.on(route, response);
        await store.refresh();
        expect(state().readError?.failure, error);
        expect(state().room, same(before));
        expect(state().confirmedOutside, isFalse);
      }
    },
  );

  test('resposta fora do contrato é recusada', () {
    for (final broken in <Object?>[
      null,
      <Object?>[],
      _json()..remove('yourMemberId'),
      _json()..['refreshAfterMs'] = '5',
      _json()..remove('canStart'),
      _json()..['minHumans'] = '4',
      _json()..['members'] = [<String, Object?>{}],
      _json()..['expiresAt'] = null,
    ]) {
      expect(() => WaitingRoom.fromJson(broken), throwsFormatException);
    }
    expect(
      () => RoomLink.fromJson({'code': 'curto', 'expiresAt': 1}),
      throwsFormatException,
    );
    expect(() => RoomInvite.listFromJson({}), throwsFormatException);
  });
}
