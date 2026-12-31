import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/social/account_scope.dart';
import 'package:limiar/core/social/room_links.dart';
import 'package:limiar/core/social/room_store.dart';
import 'package:limiar/core/social/social_store.dart';
import 'package:limiar/features/friends/friends_parts.dart';
import 'package:limiar/features/friends/friends_screen.dart';

import '../../support/social_fakes.dart';
import '../../support/table_harness.dart' show loadAppFonts, useScreen;

const _channel = MethodChannel('limiar/invite_qr');
const _codec = StandardMethodCodec();

void main() {
  setUpAll(loadAppFonts);

  late FakeSocialServer server;
  late SocialServices social;
  late ProviderContainer container;
  late TestDefaultBinaryMessenger messenger;

  setUp(() async {
    server = FakeSocialServer();
    social = await readySocial(server);
    messenger =
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
  });

  tearDown(() {
    messenger.setMockMethodCallHandler(_channel, null);
    social.session.dispose();
    social.age.dispose();
  });

  Iterable<Object> posts() => server.requests.where((r) => r.method == 'POST');

  Future<void> settle(WidgetTester tester) async {
    for (var i = 0; i < 3; i++) {
      await tester.runAsync(() => Future<void>.delayed(Duration.zero));
      await tester.pump(const Duration(milliseconds: 300));
    }
  }

  Future<void> tap(WidgetTester tester, Finder target) async {
    await tester.ensureVisible(target);
    await tester.pump();
    await tester.tap(target);
    await settle(tester);
  }

  Future<void> open(
    WidgetTester tester, {
    bool rooms = false,
    bool small = false,
  }) async {
    final roomCode = TextEditingController();
    addTearDown(roomCode.dispose);
    useScreen(
      tester,
      logical: small ? const Size(320, 568) : const Size(390, 844),
      dpr: 2,
      textScale: small ? 1.5 : 1,
    );
    await tester.pumpWidget(
      ProviderScope(
        overrides: [
          socialServicesProvider.overrideWithValue(social),
          if (rooms)
            roomServicesProvider.overrideWithValue(
              RoomServices(
                account: AccountScope(
                  session: social.session,
                  age: social.age,
                  rest: social.rest,
                ),
                links: RoomInviteLinks('limiar.mastsoft.tech'),
              ),
            ),
        ],
        child: WidgetsApp(
          color: const Color(0xFF000000),
          pageRouteBuilder: <T>(settings, builder) => PageRouteBuilder<T>(
            settings: settings,
            pageBuilder: (context, a, b) => builder(context),
          ),
          home: rooms
              ? Center(
                  child: CodeField(
                    controller: roomCode,
                    label: 'Código da sala',
                    inputKey: const Key('room-code'),
                    onSubmit: () => container
                        .read(roomStoreProvider.notifier)
                        .receiveLink(roomCode.text),
                  ),
                )
              : FriendsScreen(onBack: () {}, onProfile: () {}),
        ),
      ),
    );
    await settle(tester);
    container = ProviderScope.containerOf(
      tester.element(find.byType(rooms ? CodeField : FriendsScreen)),
    );
    if (!rooms) await tap(tester, find.text('Adicionar'));
  }

  Future<Object?> candidate(String text) async {
    final reply = Completer<ByteData?>();
    await messenger.handlePlatformMessage(
      _channel.name,
      _codec.encodeMethodCall(MethodCall('candidate', text)),
      reply.complete,
    );
    return _codec.decodeEnvelope((await reply.future)!);
  }

  testWidgets('só abre no toque e deixa QR hostil no leitor', (tester) async {
    final result = Completer<String?>();
    var opened = 0;
    messenger.setMockMethodCallHandler(_channel, (call) {
      expect(call.method, 'scan');
      opened++;
      return result.future;
    });
    await open(tester);
    expect(opened, 0);
    await tap(tester, find.text('Ler QR'));
    expect(opened, 1);

    for (final input in [
      'https://fora.example/amigo#$kOtherCode',
      'https://limiar.mastsoft.tech@fora.example/amigo#$kOtherCode',
      'https://limiar.mastsoft.tech:443/amigo#$kOtherCode',
      'https://limiar.mastsoft.tech/%61migo#$kOtherCode',
      'https://limiar.mastsoft.tech/amigo?extra=1#$kOtherCode',
      'https://limiar.mastsoft.tech/amigo#$kOtherCode!',
      'https://limiar.mastsoft.tech/sala#$kOtherCode',
      'http://limiar.mastsoft.tech/amigo#$kOtherCode',
      'javascript:alert(1)',
      kOtherCode,
    ]) {
      expect(await candidate(input), isFalse, reason: input);
    }
    expect(find.text('Pedir amizade?'), findsNothing);
    expect(posts(), isEmpty);
    expect(await candidate(kInviteLink), isTrue);
    result.complete(kInviteLink);
    await settle(tester);

    expect(find.text('Pedir amizade?'), findsOneWidget);
    expect(posts(), isEmpty);
    await tap(tester, find.text('Enviar pedido').last);
    expect(posts(), hasLength(1));
    expect(server.lastPost.body, {'code': kOtherCode});
  });

  testWidgets('QR de sala prepara a mesma entrada do código digitado', (
    tester,
  ) async {
    final result = Completer<String?>();
    messenger.setMockMethodCallHandler(_channel, (_) => result.future);
    await open(tester, rooms: true);
    await tap(tester, find.text('Ler QR'));

    const link = 'https://limiar.mastsoft.tech/sala#$kOtherCode';
    expect(await candidate(kInviteLink), isFalse);
    expect(await candidate(link), isTrue);
    result.complete(link);
    await settle(tester);

    final fromQr =
        container.read(roomStoreProvider).pendingEntry! as RoomLinkEntry;
    expect(posts(), isEmpty);
    final store = container.read(roomStoreProvider.notifier);
    store.dismissEntry(fromQr);
    expect(store.receiveCode('a7q2m-9xr4t'), isTrue);
    final fromCode =
        container.read(roomStoreProvider).pendingEntry! as RoomLinkEntry;
    expect(fromQr.code, fromCode.code);
    expect(posts(), isEmpty);
  });

  testWidgets('permissão negada preserva o código já digitado e o envio', (
    tester,
  ) async {
    var opened = 0;
    messenger.setMockMethodCallHandler(_channel, (_) async {
      opened++;
      throw PlatformException(code: 'permissionDenied');
    });
    await open(tester);
    final field = find.byKey(const Key('friends-code-input'));
    await tester.enterText(field, 'a7q2m-9xr4t');
    await tap(tester, find.text('Ler QR'));
    expect(opened, 1);
    expect(find.textContaining('Sem permissão para a câmera'), findsOneWidget);
    expect(tester.widget<EditableText>(field).controller.text, 'a7q2m-9xr4t');
    expect(posts(), isEmpty);
    await tap(tester, find.text('Enviar pedido'));
    expect(posts(), hasLength(1));
    expect(server.lastPost.body, {'code': kOtherCode});
    expect(opened, 1);
  });

  testWidgets('tela estreita com letra grande: o botão desce e o campo fica '
      'inteiro', (tester) async {
    await open(tester, small: true);
    final field = tester.getRect(find.byKey(const Key('friends-code-input')));
    final button = tester.getRect(find.text('Ler QR'));
    expect(button.top, greaterThan(field.bottom));
    expect(field.width, greaterThan(200));
    expect(tester.takeException(), isNull);
  });
}
