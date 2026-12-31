import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/push/push_api.dart';
import 'package:limiar/core/push/push_platform.dart';
import 'package:limiar/core/push/push_store.dart';
import 'package:limiar/core/social/room_links.dart';
import 'package:limiar/core/social/room_store.dart';

import '../../support/room_fakes.dart';

const _id = '0f8fad5b-d9cb-469f-a165-70867728950e';
const _tap = {'type': 'invite', 'inviteId': _id};
const _put = 'PUT /api/me/push';
const _remove = 'POST /api/me/push/remove';
const _noContent = RestResponse(204, null);

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  late AccountRig rig;
  late FakePushPlatform platform;
  late ProviderContainer container;
  late PushStore store;

  PushState state() => container.read(pushStoreProvider);

  void open() {
    container = ProviderContainer(
      overrides: [
        roomServicesProvider.overrideWithValue(
          RoomServices(
            account: rig.scope,
            links: RoomInviteLinks('limiar.example'),
          ),
        ),
        pushServicesProvider.overrideWithValue(
          PushServices(account: rig.scope, platform: platform, os: 'android'),
        ),
      ],
    );
    store = container.read(pushStoreProvider.notifier);
  }

  setUp(() {
    rig = AccountRig();
    rig.rest.defaults[_put] = _noContent;
    rig.rest.defaults[_remove] = _noContent;
    platform = FakePushPlatform();
    open();
    addTearDown(() {
      container.dispose();
      rig.dispose();
    });
  });

  group('PUSH-06', () {
    test('carga hostil é ignorada', () {
      expect(parsePushInvite(_tap), _id);
      for (final payload in <Object?>[
        null,
        'invite',
        [_id],
        <String, Object?>{},
        {'inviteId': _id},
        {'type': 'invite'},
        {'type': 'promo', 'inviteId': _id},
        {'type': 'invite', 'inviteId': 7},
        {'type': 'invite', 'inviteId': ''},
        {'type': 'invite', 'inviteId': '$_id\n'},
        {'type': 'invite', 'inviteId': '../$_id'},
        {'type': 'invite', 'inviteId': _id.toUpperCase()},
        {'type': 'invite', 'inviteId': '00000000-0000-0000-0000-000000000000'},
        {'type': 'invite', 'inviteId': _id, 'url': 'https://evil.test'},
      ]) {
        expect(parsePushInvite(payload), isNull, reason: '$payload');
      }
    });

    test('toque que abriu o app espera idade e sessão, e não aceita', () async {
      platform.tap = _tap;
      platform.listener!(PushEvent.tapped);
      await pump();
      expect(platform.tap, isNotNull);
      expect(rig.rest.requests, isEmpty);

      await rig.enter();
      expect(state().openedInviteId, _id);
      expect(rig.rest.calls, ['GET /api/invites']);
      expect(container.read(roomStoreProvider).pendingEntry, isNull);
      store.clearOpenedInvite('outro');
      expect(state().openedInviteId, _id);
      store.clearOpenedInvite(_id);
      expect(state().openedInviteId, isNull);
    });

    test(
      'toque com o app aberto só busca; carga hostil não faz nada',
      () async {
        await rig.enter();
        rig.rest.requests.clear();
        platform
          ..tap = {..._tap, 'extra': 1}
          ..listener!(PushEvent.tapped);
        await pump();
        expect(rig.rest.requests, isEmpty);
        platform
          ..tap = _tap
          ..listener!(PushEvent.tapped);
        await pump();
        expect(state().openedInviteId, _id);
        expect(rig.rest.calls, ['GET /api/invites']);
      },
    );

    test('sem permissão ou sem push, o convite aparece', () async {
      rig.rest.defaults['GET /api/invites'] = const RestResponse(200, [
        {
          'inviteId': _id,
          'hostNickname': 'Corvo',
          'avatarSku': null,
          'fillWithBots': false,
          'expiresAt': 1,
        },
      ]);
      for (final permission in [
        PushPermission.denied,
        PushPermission.unavailable,
      ]) {
        platform.current = permission;
        rig.session.userId == null ? await rig.enter() : await store.refresh();
        expect(await store.enable(), isFalse);
        final invites = container.read(roomStoreProvider).invites!;
        expect(invites.requireValue!.single.inviteId, _id);
      }
      expect(platform.calls, isNot(contains('request')));
      expect(platform.calls, isNot(contains('token')));
    });
  });

  test('sem serviços, o canal nativo nem é chamado', () async {
    final calls = <String>[];
    final messenger =
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    messenger.setMockMethodCallHandler(kPushChannel, (call) async {
      calls.add(call.method);
      return null;
    });
    addTearDown(() => messenger.setMockMethodCallHandler(kPushChannel, null));
    final off = ProviderContainer();
    addTearDown(off.dispose);
    final notifier = off.read(pushStoreProvider.notifier);
    await notifier.refresh();
    expect(await notifier.enable(), isFalse);
    expect(await notifier.openSettings(), isFalse);
    expect(calls, isEmpty);
  });

  test(
    'abrir o app não pede permissão nem registra, mesmo já concedida',
    () async {
      platform.current = PushPermission.granted; // Android 12 ou menor
      await rig.enter();
      await store.refresh();
      platform.listener!(PushEvent.tokenChanged);
      await pump();
      expect(state().permission, PushPermission.granted);
      expect(platform.calls.toSet(), {'permission'});
      expect(rig.rest.calls.toSet(), {'GET /api/invites'});
    },
  );

  test('ligar pede, registra, e a próxima abertura renova', () async {
    await rig.enter();
    expect(await store.enable(), isTrue);
    expect(rig.rest.to(_put).single.body, {
      'platform': 'android',
      'environment': 'production',
      'token': 'token-1',
    });
    expect(rig.tokens.notes[kPushOwnerNote], 'user-1');
    await store.refresh();
    expect(rig.rest.to(_put), hasLength(1));

    container.dispose();
    open();
    state();
    await pump();
    expect(rig.rest.to(_put), hasLength(2));
    expect(state().registered, isTrue);
    expect(platform.calls.where((c) => c == 'request'), hasLength(1));
  });

  test('recusou: não registra nem pede de novo', () async {
    platform.answer = PushPermission.denied;
    await rig.enter();
    expect(await store.enable(), isFalse);
    expect(await store.enable(), isFalse);
    expect(platform.calls.where((c) => c == 'request'), hasLength(1));
    expect(rig.rest.to(_put), isEmpty);
    expect(await store.openSettings(), isTrue);
  });

  test('token novo troca o registro e apaga o antigo', () async {
    await rig.enter();
    await store.enable();
    platform
      ..deviceToken = 'token-2'
      ..listener!(PushEvent.tokenChanged)
      ..listener!(PushEvent.tokenChanged);
    await pump();
    expect(rig.rest.to(_put), hasLength(2));
    expect(rig.rest.to(_remove).single.body, {'token': 'token-1'});
  });

  test('desligar apaga no servidor e no aparelho, também sem rede', () async {
    await rig.enter();
    await store.enable();
    expect(await store.disable(), isTrue);
    expect(rig.rest.to(_remove).single.body, {'token': 'token-1'});
    expect(platform.calls.last, 'delete');
    expect(rig.tokens.notes[kPushOwnerNote], isNull);
    expect(state().registered, isFalse);

    await store.enable();
    rig.rest.on(_remove, noNetwork);
    expect(await store.disable(), isFalse);
    expect(state().actionError!.failure, PushFailure.network);
    expect(platform.calls.last, 'delete');
    expect(rig.tokens.notes[kPushOwnerNote], isNull);
  });

  test(
    'troca de conta para o aparelho; a conta nova não herda o aviso',
    () async {
      await rig.enter();
      await store.enable();
      platform.tap = _tap;
      platform.listener!(PushEvent.tapped);
      await pump();
      platform.canDelete = false; // sem rede: tenta de novo depois
      await rig.switchAccount();
      expect(state().openedInviteId, isNull);
      expect(state().registered, isFalse);
      expect(rig.tokens.notes[kPushOwnerNote], 'user-1');
      platform.canDelete = true;
      await store.refresh();
      expect(platform.calls.last, 'delete');
      expect(rig.tokens.notes[kPushOwnerNote], isNull);
      expect(rig.rest.to(_put), hasLength(1));
      expect(await store.enable(), isTrue);
      expect(rig.rest.to(_put).last.bearer, 'access-2');
    },
  );

  test('registro no ar durante a troca não vale para a conta nova', () async {
    await rig.enter();
    final slow = Completer<RestResponse>();
    rig.rest.on(_put, slow.future);
    final enabling = store.enable();
    await pump();
    await rig.switchAccount();
    slow.complete(_noContent);
    expect(await enabling, isFalse);
    await pump();
    expect(state().registered, isFalse);
    expect(state().busy, isFalse);
    expect(platform.calls, contains('delete'));
    expect(rig.tokens.notes[kPushOwnerNote], isNull);
  });

  test('preferências', () async {
    await rig.enter();
    rig.rest
      ..on(
        'GET /api/me/push',
        const RestResponse(200, {'invitesEnabled': true, 'showNickname': true}),
      )
      ..on('PUT /api/me/push/invites', _noContent)
      ..on('GET /api/me/push', const RestResponse(404, null));
    await store.loadPreferences();
    expect(state().preferences!.requireValue.showNickname, isTrue);
    const hidden = PushPreferences(invitesEnabled: false, showNickname: false);
    expect(await store.setPreferences(hidden), isTrue);
    expect(rig.rest.requests.last.body, {
      'invitesEnabled': false,
      'showNickname': false,
    });
    expect(state().preferences!.requireValue.showNickname, isFalse);
    await store.loadPreferences();
    expect(
      (state().preferences!.error! as PushException).failure,
      PushFailure.unavailable,
    );
  });

  test(
    'canal: token validado, sem aparecer em texto; erro vira ausência',
    () async {
      final messenger =
          TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
      addTearDown(() => messenger.setMockMethodCallHandler(kPushChannel, null));
      const channel = ChannelPushPlatform();
      Object? reply;
      messenger.setMockMethodCallHandler(kPushChannel, (_) async => reply);
      reply = {'token': 'segredo', 'environment': 'sandbox'};
      final token = await channel.token();
      expect((token!.value, token.environment), ('segredo', 'sandbox'));
      expect('$token', isNot(contains('segredo')));
      for (final bad in <Object?>[
        null,
        {'token': '', 'environment': 'sandbox'},
        {'token': 'a b', 'environment': 'sandbox'},
        {'token': 'x' * 4097, 'environment': 'sandbox'},
        {'token': 'x', 'environment': 'dev'},
      ]) {
        reply = bad;
        expect(await channel.token(), isNull);
      }
      reply = 'granted';
      expect(await channel.permission(), PushPermission.granted);
      messenger.setMockMethodCallHandler(
        kPushChannel,
        (_) async => throw PlatformException(code: 'x', message: 'segredo'),
      );
      expect(await channel.permission(), PushPermission.unavailable);
      expect(await channel.deleteToken(), isFalse);
      messenger.setMockMethodCallHandler(kPushChannel, null);
      expect(await channel.token(), isNull);
    },
  );
}
