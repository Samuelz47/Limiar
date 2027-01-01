import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/social/invite_link_platform.dart';
import 'package:limiar/core/social/invite_link_store.dart';
import 'package:limiar/core/social/room_store.dart';
import 'package:limiar/core/social/social_invites.dart';
import 'package:limiar/core/social/social_store.dart';

import '../../support/auth_fakes.dart';

const _site = 'limiar.mastsoft.tech';
const _codeA = 'K7Q2M9XR4T';
const _codeB = 'B8R3N0YS5V';
const _friendA = 'https://$_site/amigo#$_codeA';
const _friendASlash = 'https://$_site/amigo/#$_codeA';
const _friendB = 'https://$_site/amigo#$_codeB';
const _roomA = 'https://$_site/sala#$_codeA';
const _roomB = 'https://$_site/sala/#$_codeB';

class FakeInviteLinkPlatform implements InviteLinkPlatform {
  String? _pending;
  void Function()? _listener;
  int takeCalls = 0;

  void queue(String link) {
    _pending = link;
  }

  void emit(String link) {
    _pending = link;
    _listener?.call();
  }

  @override
  void Function() listen(void Function() onReceived) {
    _listener = onReceived;
    return () {
      if (identical(_listener, onReceived)) _listener = null;
    };
  }

  @override
  Future<String?> takeLink() async {
    takeCalls++;
    final value = _pending;
    _pending = null;
    return value;
  }
}

class _CountingRest implements RestClient {
  int calls = 0;

  @override
  Future<RestResponse> send(RestRequest request) async {
    calls++;
    return const RestResponse(200, <String, dynamic>{});
  }
}

class _CompleterAgeSource implements AgeSignalSource {
  final Completer<AgeSignal> completer = Completer<AgeSignal>();

  @override
  Future<AgeSignal> check() => completer.future;
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  late _CountingRest rest;
  late FakeInviteLinkPlatform platform;
  late AgeController age;
  late AuthSession session;
  late ProviderContainer container;
  late Duration now;

  Future<void> flush() async {
    for (var i = 0; i < 4; i++) {
      await Future<void>.delayed(Duration.zero);
    }
  }

  Future<void> mount({
    AgeSignalSource? ageSource,
    bool signIn = true,
    String? initialLink,
  }) async {
    now = const Duration(minutes: 30);
    rest = _CountingRest();
    platform = FakeInviteLinkPlatform();
    if (initialLink != null) platform.queue(initialLink);
    age = AgeController(
      source: ageSource ?? const FixedAgeSignalSource(AgeSignal.adult),
    )..start();
    if (ageSource == null) await flush();
    session = AuthSession(
      api: FakeAuthApi(),
      store: MemoryTokenStore(
        tokens: signIn ? fakeTokens(1, expiresAt: 5000000000000) : null,
      ),
      platform: 'android',
      appVersion: '1',
      isOpen: () => age.entered,
    );
    if (signIn) await session.accessToken();
    container = ProviderContainer(
      overrides: [
        socialServicesProvider.overrideWithValue(
          SocialServices(
            session: session,
            age: age,
            rest: rest,
            links: FriendInviteLinks(_site),
          ),
        ),
        inviteLinkPlatformProvider.overrideWithValue(platform),
        inviteLinkClockProvider.overrideWithValue(() => now),
      ],
    );
    final createdContainer = container;
    final createdSession = session;
    final createdAge = age;
    addTearDown(() {
      createdContainer.dispose();
      createdSession.dispose();
      createdAge.dispose();
    });
    container.read(inviteLinkStoreProvider);
    await flush();
  }

  test('abertura com app fechado prepara confirmação sem chamar o servidor', () async {
    await mount(initialLink: _friendA);
    expect(container.read(socialStoreProvider).pendingInvite?.code, _codeA);
    expect(container.read(roomStoreProvider).pendingEntry, isNull);
    expect(rest.calls, 0);
  });

  test('link hostil ou malformado é ignorado em silêncio e não apaga link válido', () async {
    await mount(initialLink: _friendA);
    final before = container.read(socialStoreProvider).pendingInvite;
    for (final bad in [
      'limiar://amigo#$_codeB',
      'https://outro.example/amigo#$_codeB',
      'https://$_site/amigo',
      'https://$_site/amigo?x=1#$_codeB',
      'https://$_site/termos#$_codeB',
    ]) {
      platform.emit(bad);
      await flush();
      expect(container.read(socialStoreProvider).pendingInvite, same(before));
      expect(container.read(roomStoreProvider).pendingEntry, isNull);
    }
    expect(rest.calls, 0);
  });

  test('dois links seguidos: vale o último, inclusive trocando entre amigo e sala', () async {
    await mount();
    platform.emit(_friendA);
    await flush();
    expect(container.read(socialStoreProvider).pendingInvite?.code, _codeA);

    // Segundo link de amigo substitui o primeiro.
    platform.emit(_friendB);
    await flush();
    expect(container.read(socialStoreProvider).pendingInvite?.code, _codeB);

    // Link de sala substitui o de amigo e limpa pendência de amizade (e marca fromSystemLink).
    platform.emit(_roomA);
    await flush();
    expect(container.read(socialStoreProvider).pendingInvite, isNull);
    final roomEntry = container.read(roomStoreProvider).pendingEntry! as RoomLinkEntry;
    expect(roomEntry.code, _codeA);
    expect(roomEntry.fromSystemLink, isTrue);

    // Segundo link de sala (com barra) substitui o primeiro.
    platform.emit(_roomB);
    await flush();
    final roomEntry2 = container.read(roomStoreProvider).pendingEntry! as RoomLinkEntry;
    expect(roomEntry2.code, _codeB);
    expect(roomEntry2.fromSystemLink, isTrue);

    // Link de amigo de volta limpa a pendência de sala.
    platform.emit(_friendA);
    await flush();
    expect(container.read(roomStoreProvider).pendingEntry, isNull);
    expect(container.read(socialStoreProvider).pendingInvite?.code, _codeA);
    expect(rest.calls, 0);
  });

  test('SEC-S1-133: deduplica enquanto pendente, mas reabre após dispensar', () async {
    await mount();
    platform.emit(_friendA);
    await flush();
    final first = container.read(socialStoreProvider).pendingInvite!;

    // Repetição imediata (com ou sem barra) enquanto pendente não duplica.
    platform.emit(_friendA);
    await flush();
    expect(container.read(socialStoreProvider).pendingInvite, same(first));

    platform.emit(_friendASlash);
    await flush();
    expect(container.read(socialStoreProvider).pendingInvite, same(first));

    // Depois de "Agora não" (dispensar), o mesmo link volta a funcionar.
    container.read(socialStoreProvider.notifier).dismissInvite(first);
    await flush();
    expect(container.read(socialStoreProvider).pendingInvite, isNull);
    platform.emit(_friendA);
    await flush();
    expect(container.read(socialStoreProvider).pendingInvite?.code, _codeA);
  });

  test('SEC-S1-132 e SEC-S1-143: link pendente vence em 10 min ou com relógio atrasado', () async {
    await mount(initialLink: _friendA);
    expect(container.read(socialStoreProvider).pendingInvite?.code, _codeA);

    now += const Duration(minutes: 9, seconds: 59);
    expect(
      container.read(inviteLinkStoreProvider.notifier).expireIfStale(),
      isFalse,
    );
    expect(container.read(socialStoreProvider).pendingInvite?.code, _codeA);

    now += const Duration(seconds: 1);
    expect(
      container.read(inviteLinkStoreProvider.notifier).expireIfStale(),
      isTrue,
    );
    expect(container.read(socialStoreProvider).pendingInvite, isNull);
    expect(container.read(inviteLinkStoreProvider).lastHandled, isNull);

    // Diferença negativa (relógio atrasado) também conta como vencida.
    platform.emit(_roomA);
    await flush();
    expect(container.read(roomStoreProvider).pendingEntry, isNotNull);
    now -= const Duration(seconds: 1);
    expect(
      container.read(inviteLinkStoreProvider.notifier).expireIfStale(),
      isTrue,
    );
    expect(container.read(roomStoreProvider).pendingEntry, isNull);
  });

  test('SEC-S1-143: prazo e clearPending nunca apagam código digitado ou colado depois do link', () async {
    await mount(initialLink: _roomA);
    expect(
      (container.read(roomStoreProvider).pendingEntry! as RoomLinkEntry).code,
      _codeA,
    );

    // Usuário digita outro código de sala manualmente: substitui o link e solta a posse do store.
    expect(container.read(roomStoreProvider.notifier).receiveCode(_codeB), isTrue);
    await flush();
    now += kInviteLinkTtl + const Duration(minutes: 1);
    container.read(inviteLinkStoreProvider.notifier).expireIfStale();
    container.read(inviteLinkStoreProvider.notifier).clearPending();
    final typed = container.read(roomStoreProvider).pendingEntry! as RoomLinkEntry;
    expect(typed.code, _codeB);
    expect(typed.fromSystemLink, isFalse);

    // Mesmo cuidado para amizade colada depois de um link de amizade.
    platform.emit(_friendA);
    await flush();
    expect(container.read(socialStoreProvider.notifier).receiveLink(_friendB), isTrue);
    await flush();
    container.read(inviteLinkStoreProvider.notifier).clearPending();
    expect(container.read(socialStoreProvider).pendingInvite?.code, _codeB);
  });

  test('link recebido antes do login sobrevive à entrada na primeira conta', () async {
    await mount(signIn: false, initialLink: _roomA);
    expect(container.read(roomStoreProvider).ready, isFalse);
    expect(
      (container.read(roomStoreProvider).pendingEntry! as RoomLinkEntry).code,
      _codeA,
    );
    await session.accessToken();
    await flush();
    expect(container.read(roomStoreProvider).ready, isTrue);
    expect(
      (container.read(roomStoreProvider).pendingEntry! as RoomLinkEntry).code,
      _codeA,
    );
    expect(rest.calls, 0);
  });

  test('link recebido antes da idade liberada sobrevive; bloqueado é descartado', () async {
    final source = _CompleterAgeSource();
    await mount(ageSource: source, signIn: false, initialLink: _friendA);
    expect(container.read(socialStoreProvider).pendingInvite?.code, _codeA);

    source.completer.complete(AgeSignal.adult);
    await flush();
    expect(container.read(socialStoreProvider).pendingInvite?.code, _codeA);

    // Sinal tardio de menor descarta a pendência, limpa o canal nativo e ignora novos links.
    final minorSource = _CompleterAgeSource();
    await mount(ageSource: minorSource, signIn: false, initialLink: _friendA);
    platform.queue(_roomA);
    minorSource.completer.complete(AgeSignal.minor);
    await flush();
    expect(container.read(socialStoreProvider).pendingInvite, isNull);
    expect(await platform.takeLink(), isNull);
    platform.emit(_roomB);
    await flush();
    expect(container.read(roomStoreProvider).pendingEntry, isNull);
    expect(await platform.takeLink(), isNull);

    // Bloqueio já conhecido na abertura também descarta e limpa o canal nativo.
    await mount(
      ageSource: const FixedAgeSignalSource(AgeSignal.minor),
      signIn: false,
      initialLink: _friendA,
    );
    expect(container.read(socialStoreProvider).pendingInvite, isNull);
    expect(await platform.takeLink(), isNull);
  });

  test('troca de conta descarta link pendente de amigo e de sala', () async {
    await mount(initialLink: _friendA);
    expect(container.read(socialStoreProvider).pendingInvite?.code, _codeA);

    await session.switchTo(
      'user-1',
      (_, _) async =>
          fakeTokens(2, expiresAt: 5000000000000, userId: 'user-2'),
    );
    await flush();
    expect(container.read(socialStoreProvider).pendingInvite, isNull);

    platform.emit(_roomA);
    await flush();
    expect(container.read(roomStoreProvider).pendingEntry, isNotNull);

    await session.switchTo(
      'user-2',
      (_, _) async =>
          fakeTokens(3, expiresAt: 5000000000000, userId: 'user-3'),
    );
    await flush();
    expect(container.read(roomStoreProvider).pendingEntry, isNull);
  });

  test('SEC-S1-136: dispose do lobby antigo não desliga o ouvinte do lobby novo', () async {
    const channel = MethodChannel('limiar/invite_links_sec136');
    final messenger =
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    final oldPlatform = ChannelInviteLinkPlatform(channel);
    final newPlatform = ChannelInviteLinkPlatform(channel);

    var oldCalls = 0;
    var newCalls = 0;
    final stopOld = oldPlatform.listen(() => oldCalls++);
    final stopNew = newPlatform.listen(() => newCalls++);

    // O lobby antigo faz dispose depois de o novo já ter assumido o canal.
    stopOld();

    await messenger.handlePlatformMessage(
      channel.name,
      const StandardMethodCodec().encodeMethodCall(const MethodCall('received')),
      (_) {},
    );
    expect(oldCalls, 0);
    expect(newCalls, 1);

    stopNew();
    await messenger.handlePlatformMessage(
      channel.name,
      const StandardMethodCodec().encodeMethodCall(const MethodCall('received')),
      (_) {},
    );
    expect(newCalls, 1);
  });

  test('ChannelInviteLinkPlatform consome takeLink, escuta received e tolera plugin ausente', () async {
    const channel = MethodChannel('limiar/invite_links_test');
    final messenger =
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    String? nativePending = _friendA;
    messenger.setMockMethodCallHandler(channel, (call) async {
      if (call.method == 'takeLink') {
        final v = nativePending;
        nativePending = null;
        return v;
      }
      return null;
    });
    addTearDown(() => messenger.setMockMethodCallHandler(channel, null));

    final chPlatform = ChannelInviteLinkPlatform(channel);
    var received = 0;
    final stop = chPlatform.listen(() => received++);
    expect(await chPlatform.takeLink(), _friendA);
    expect(await chPlatform.takeLink(), isNull);

    await messenger.handlePlatformMessage(
      channel.name,
      const StandardMethodCodec().encodeMethodCall(const MethodCall('received')),
      (_) {},
    );
    expect(received, 1);

    // Canal sem implementação nativa retorna null sem exceção.
    final missing = ChannelInviteLinkPlatform(
      const MethodChannel('limiar/invite_links_missing'),
    );
    expect(await missing.takeLink(), isNull);
    stop();
  });
}
