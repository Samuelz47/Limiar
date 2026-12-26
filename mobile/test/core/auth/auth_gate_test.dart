import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_gate.dart';
import 'package:limiar/core/auth/auth_session.dart';

import '../../support/auth_fakes.dart';

final DateTime _t0 = DateTime.utc(2026, 12, 16, 12);

void main() {
  late FakeAuthApi api;
  late MemoryTokenStore store;
  late AuthSession session;
  var childTaps = 0;
  var renewed = 0;

  Future<void> pumpGate(WidgetTester tester) async {
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery(
          data: const MediaQueryData(size: Size(390, 844)),
          child: AuthGate(
            session: session,
            onSessionRenewed: () => renewed++,
            child: GestureDetector(
              key: const Key('app-below'),
              behavior: HitTestBehavior.opaque,
              onTap: () => childTaps++,
              child: const SizedBox.expand(),
            ),
          ),
        ),
      ),
    );
  }

  setUp(() {
    api = FakeAuthApi();
    store = MemoryTokenStore(
      tokens: fakeTokens(100, expiresAt: _t0.millisecondsSinceEpoch + 5000),
    );
    session = AuthSession(
      api: api,
      store: store,
      platform: 'ios',
      appVersion: '1',
      now: () => _t0,
    );
    childTaps = 0;
    renewed = 0;
  });

  testWidgets(
    '1º acesso: nenhuma tela de login nem aviso, o app aparece direto',
    (tester) async {
      store.tokens = null;
      await pumpGate(tester);
      expect(find.byKey(kAuthNoticeKey), findsNothing);

      await tester.runAsync(session.accessToken);
      await tester.pump();

      expect(session.status, AuthStatus.signedIn);
      expect(find.byKey(kAuthNoticeKey), findsNothing);
      expect(find.byKey(const Key('app-below')), findsOneWidget);
      expect(childTaps, 0);
      await tester.tap(find.byKey(const Key('app-below')));
      expect(childTaps, 1);
    },
  );

  testWidgets(
    'refresh recusado: aviso em tela cheia, o toque não chega ao app e nada é criado',
    (tester) async {
      api.script.add(
        const AuthException(AuthFailure.invalidRefresh, status: 401),
      );
      await pumpGate(tester);

      await tester.runAsync(
        () => session.accessToken().catchError((Object _) => ''),
      );
      await tester.pump();

      expect(find.byKey(kAuthNoticeKey), findsOneWidget);
      expect(find.text(kSessionLostTitle), findsOneWidget);
      expect(find.text(kSessionLostText), findsOneWidget);
      expect(find.text(kSessionLostAction), findsOneWidget);
      // o app continua montado por baixo, mas não recebe toque
      expect(find.byKey(const Key('app-below')), findsOneWidget);
      await tester.tapAt(const Offset(20, 20));
      expect(childTaps, 0);
      expect(api.guestCalls, 0);
      expect(renewed, 0);
    },
  );

  testWidgets('CONTINUAR abre a conta nova, some o aviso e o app reconecta', (
    tester,
  ) async {
    api.script.add(
      const AuthException(AuthFailure.invalidRefresh, status: 401),
    );
    await pumpGate(tester);
    await tester.runAsync(
      () => session.accessToken().catchError((Object _) => ''),
    );
    await tester.pump();

    await tester.tap(find.byKey(kAuthNoticeActionKey));
    await tester.runAsync(
      () => Future<void>.delayed(const Duration(milliseconds: 20)),
    );
    await tester.pump();

    expect(api.guestCalls, 1);
    expect(session.status, AuthStatus.signedIn);
    expect(find.byKey(kAuthNoticeKey), findsNothing);
    expect(renewed, 1);
  });

  testWidgets('conta suspensa: aviso sem botão', (tester) async {
    api.script.add(const AuthException(AuthFailure.accountBanned, status: 403));
    await pumpGate(tester);
    await tester.runAsync(
      () => session.accessToken().catchError((Object _) => ''),
    );
    await tester.pump();

    expect(find.text(kAccountBannedTitle), findsOneWidget);
    expect(find.text(kAccountBannedText), findsOneWidget);
    expect(find.byKey(kAuthNoticeActionKey), findsNothing);
  });

  testWidgets('limite de contas na rede: TENTAR DE NOVO', (tester) async {
    store.tokens = null;
    api.script.add(const AuthException(AuthFailure.guestLimit, status: 429));
    await pumpGate(tester);
    await tester.runAsync(
      () => session.accessToken().catchError((Object _) => ''),
    );
    await tester.pump();

    expect(find.text(kGuestLimitTitle), findsOneWidget);
    expect(find.text(kGuestLimitAction), findsOneWidget);

    await tester.tap(find.byKey(kAuthNoticeActionKey));
    await tester.runAsync(
      () => Future<void>.delayed(const Duration(milliseconds: 20)),
    );
    await tester.pump();

    expect(session.status, AuthStatus.signedIn);
    expect(find.byKey(kAuthNoticeKey), findsNothing);
  });

  test('textos do aviso: PT-BR, sem marca de terceiros', () {
    final all = <String>[
      kSessionLostTitle,
      kSessionLostText,
      kSessionLostAction,
      kAccountBannedTitle,
      kAccountBannedText,
      kGuestLimitTitle,
      kGuestLimitText,
      kGuestLimitAction,
    ].join(' ').toLowerCase();
    for (final banned in <String>[
      'poker',
      'blackjack',
      'texas',
      'google',
      'apple',
    ]) {
      expect(all, isNot(contains(banned)));
    }
  });
}
