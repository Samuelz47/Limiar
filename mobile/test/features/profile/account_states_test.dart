/// Estados da conta no app (M4-T34, `docs/05` §4.8): vinculada, convidada, recusada, conflito,
/// excluindo e suspensa, no celular pequeno e no iPad.
library;

import 'dart:async';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/content_width.dart';
import 'package:limiar/core/auth/account_api.dart';
import 'package:limiar/core/auth/account_screens.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_gate.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/store_platform.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/features/profile/account_panel.dart';
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/profile_screen.dart';
import 'package:limiar/features/profile/wallet_store.dart';

import '../../support/account_fakes.dart';
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart';

const List<(String, Size)> kSizes = <(String, Size)>[
  ('celular 360×640', Size(360, 640)),
  ('iPad 744×1133', Size(744, 1133)),
  ('iPad 1032×1376', Size(1032, 1376)),
];

/// Perfil por baixo do aviso, como no app: o `AuthGate` cobre tudo.
Future<AccountHarness> openProfile(
  WidgetTester tester,
  Size size, {
  StoreProvider provider = StoreProvider.google,
  StoreEntry entry = StoreEntry.signedIn,
  AccountHarness? harness,
  double textScale = 1,
}) async {
  useScreen(tester, logical: size, dpr: 2, textScale: textScale);
  final h = harness ?? AccountHarness(provider: provider, entry: entry);
  addTearDown(h.account.dispose);
  await h.load();
  final equipped = EquippedStore();
  final wallet = WalletStore(api: ProfileApi(authedFor(FakeShopServer())));
  addTearDown(() {
    wallet.dispose();
    equipped.dispose();
  });
  await tester.pumpWidget(
    WidgetsApp(
      color: const Color(0xFF000000),
      pageRouteBuilder: <T>(settings, builder) => PageRouteBuilder<T>(
        settings: settings,
        pageBuilder: (context, a, b) => builder(context),
      ),
      home: AuthGate(
        session: h.session,
        account: h.account,
        child: PixelGrid(
          child: ProfileScreen(
            displayName: 'Jogador_482',
            equipped: equipped,
            wallet: wallet,
            account: h.account,
          ),
        ),
      ),
    ),
  );
  return h;
}

/// Deixa as chamadas falsas (microtarefas) e o redesenho terminarem.
Future<void> settle(WidgetTester tester) async {
  for (var i = 0; i < 4; i++) {
    await tester.pump(const Duration(milliseconds: 10));
  }
}

Future<void> tapKey(WidgetTester tester, Key key) async {
  await tester.ensureVisible(find.byKey(key));
  await tester.pump();
  await tester.tap(find.byKey(key));
  await settle(tester);
}

void expectNotCutOff(WidgetTester tester, Size size) {
  expect(tester.takeException(), isNull);
  // no iPad o conteúdo não passa de 600 dp
  for (final e in find.byType(PixelPanel).evaluate()) {
    final width = e.size!.width;
    expect(width, lessThanOrEqualTo(size.width));
    expect(width, lessThanOrEqualTo(kMaxContentWidthDp));
  }
}

void main() {
  setUpAll(loadAppFonts);

  for (final (name, size) in kSizes) {
    group(name, () {
      testWidgets('vinculada: os dois vínculos, sem botão de salvar', (
        tester,
      ) async {
        final h = await openProfile(tester, size);
        h.applyMe(google: true);
        await settle(tester);
        expect(find.text('Google Play Games: salva'), findsOneWidget);
        expect(find.text('Game Center: não salva'), findsOneWidget);
        expect(
          find.text(linkedStateText(StoreProvider.google)),
          findsOneWidget,
        );
        expect(find.byKey(kAccountSaveKey), findsNothing);
        expect(find.byKey(kAccountDeleteKey), findsOneWidget);
        expect(find.text(kOtherPlatformNote), findsOneWidget);
        expect(h.api.calls, isEmpty); // já salva: nada é pedido
        expectNotCutOff(tester, size);
      });

      testWidgets('vinculada nos dois (Google e Apple)', (tester) async {
        final h = await openProfile(
          tester,
          size,
          provider: StoreProvider.apple,
        );
        h.applyMe(google: true, apple: true);
        await settle(tester);
        expect(find.text('Google Play Games: salva'), findsOneWidget);
        expect(find.text('Game Center: salva'), findsOneWidget);
        expect(find.text(linkedStateText(StoreProvider.apple)), findsOneWidget);
        expectNotCutOff(tester, size);
      });

      testWidgets(
        'conta gravada e perfil disponível: nada é vinculado sem toque',
        (tester) async {
          final store = AccountHarness().tokenStore;
          final h = await openProfile(
            tester,
            size,
            harness: AccountHarness(store: store),
          );
          h.applyMe();
          await settle(tester);
          expect(find.byKey(kSavePromptKey), findsOneWidget);
          expect(
            find.text(savePromptText('Google Play Games')),
            findsOneWidget,
          );
          expect(h.api.calls, isEmpty);
          expectNotCutOff(tester, size);
          await tapKey(tester, kSavePromptLaterKey);
          expect(find.byKey(kSavePromptKey), findsNothing);
          expect(h.api.calls, isEmpty);
          expect(store.notes, contains('asked.user-9'));
          expect(find.text(kGuestStateText), findsOneWidget);
          expect(
            find.text(saveWarningText(StoreProvider.google)),
            findsOneWidget,
          );

          // próxima abertura: não pergunta de novo
          final next = AccountHarness(store: store);
          addTearDown(next.account.dispose);
          await next.load();
          next.applyMe();
          await settle(tester);
          expect(next.account.savePrompt, isFalse);
          expect(next.api.calls, isEmpty);
        },
      );

      testWidgets('SALVAR na pergunta vincula; falha mantém a pergunta', (
        tester,
      ) async {
        final h = await openProfile(tester, size);
        h.api.linkScript.add(
          const AccountException(AccountFailure.unavailable),
        );
        h.applyMe();
        await settle(tester);
        await tapKey(tester, kSavePromptSaveKey);
        expect(find.byKey(kSavePromptKey), findsOneWidget);
        expect(
          find.descendant(
            of: find.byKey(kSavePromptKey),
            matching: find.text(storeFailedText(StoreProvider.google)),
          ),
          findsOneWidget,
        );
        expect(h.tokenStore.notes, isEmpty);
        expectNotCutOff(tester, size);
        await tapKey(tester, kSavePromptSaveKey);
        expect(find.byKey(kSavePromptKey), findsNothing);
        expect(find.text('Google Play Games: salva'), findsOneWidget);
        expect(h.api.calls.where((c) => c.startsWith('link')), hasLength(2));
      });

      testWidgets('convidada: o botão do Perfil salva', (tester) async {
        final h = await openProfile(tester, size);
        h.applyMe();
        await settle(tester);
        await tapKey(tester, kSavePromptLaterKey);
        expect(find.text('Google Play Games: não salva'), findsOneWidget);
        expect(find.text(kGuestStateText), findsOneWidget);
        expect(find.text('SALVAR NO Play Games'), findsOneWidget);
        h.api.linkScript.add(
          const AccountException(AccountFailure.unavailable),
        );
        await tapKey(tester, kAccountSaveKey);
        expect(
          find.text(storeFailedText(StoreProvider.google)),
          findsOneWidget,
        );
        await tapKey(tester, kAccountSaveKey); // agora dá certo
        expect(find.text('Google Play Games: salva'), findsOneWidget);
        expectNotCutOff(tester, size);
      });

      testWidgets('recusada no Android: aviso e botão que pede a entrada', (
        tester,
      ) async {
        final h = await openProfile(tester, size, entry: StoreEntry.declined);
        h.platform.afterSignIn = StoreEntry.declined;
        h.applyMe();
        await settle(tester);
        expect(find.text(kDeclinedAndroidText), findsOneWidget);
        expect(h.api.calls, isEmpty);
        await tapKey(tester, kAccountSaveKey);
        expect(h.platform.calls, contains('signIn'));
        expect(find.text(kDeclinedAndroidText), findsOneWidget);
        expect(h.api.calls, isEmpty);
        expectNotCutOff(tester, size);
      });

      testWidgets('recusada no iOS: manda entrar nos Ajustes', (tester) async {
        final h = await openProfile(
          tester,
          size,
          provider: StoreProvider.apple,
          entry: StoreEntry.declined,
        );
        h.applyMe();
        await settle(tester);
        expect(find.text(kDeclinedIosText), findsOneWidget);
        expect(find.text('SALVAR NO Game Center'), findsOneWidget);
        expectNotCutOff(tester, size);
      });

      testWidgets('indisponível: sem botão', (tester) async {
        final h = await openProfile(
          tester,
          size,
          entry: StoreEntry.unavailable,
        );
        h.applyMe();
        await settle(tester);
        expect(find.text(kUnavailableStateText), findsOneWidget);
        expect(find.byKey(kAccountSaveKey), findsNothing);
        expectNotCutOff(tester, size);
      });

      testWidgets('código da conta: copiar', (tester) async {
        String? copied;
        tester.binding.defaultBinaryMessenger.setMockMethodCallHandler(
          SystemChannels.platform,
          (call) async {
            if (call.method == 'Clipboard.setData') {
              copied = (call.arguments as Map)['text'] as String;
            }
            return null;
          },
        );
        addTearDown(
          () => tester.binding.defaultBinaryMessenger.setMockMethodCallHandler(
            SystemChannels.platform,
            null,
          ),
        );
        final h = await openProfile(tester, size);
        h.applyMe(google: true);
        await settle(tester);
        await tapKey(tester, kAccountCopyKey);
        expect(copied, 'user-9');
        expect(find.text(kCopiedAction), findsOneWidget);
      });

      testWidgets('conflito: mostra as duas contas e o que se perde', (
        tester,
      ) async {
        final h = await openProfile(tester, size);
        h.api.linkScript.add(fakeConflict());
        h.applyMe();
        await settle(tester);
        expect(find.byKey(kConflictScreenKey), findsNothing);
        await tapKey(tester, kSavePromptSaveKey);
        expect(find.byKey(kConflictScreenKey), findsOneWidget);
        expect(find.text('Audaz_Corvo_221'), findsOneWidget);
        expect(find.text('Feliz_Lobo_407'), findsOneWidget);
        expect(find.text(conflictLeftBehindText(2000)), findsOneWidget);
        expect(find.text('desde ${formatDay(1796320800000)}'), findsOneWidget);
        expectNotCutOff(tester, size);

        await tapKey(tester, kConflictKeepKey);
        expect(find.byKey(kConflictScreenKey), findsNothing);
        expect(find.text(kKeptStateText), findsOneWidget);
        expect(h.tokenStore.notes, contains('kept.user-9'));
        expect(h.api.calls.where((c) => c.startsWith('switch')), isEmpty);
        expect(h.session.userId, 'user-9');

        // o app não pergunta de novo sozinho, mas o jogador pode
        h.api.linkScript.add(fakeConflict());
        await tapKey(tester, kAccountSaveKey);
        expect(find.byKey(kConflictScreenKey), findsOneWidget);
      });

      testWidgets('conflito: usar a conta salva troca a sessão', (
        tester,
      ) async {
        final h = await openProfile(tester, size);
        h.api.linkScript.add(fakeConflict(currentLinked: true));
        h.applyMe();
        await settle(tester);
        await tapKey(tester, kSavePromptSaveKey);
        expect(find.text(kConflictKeptOtherSaved), findsOneWidget);
        h.api.switchScript.add(
          const AccountException(AccountFailure.seated, status: 409),
        );
        await tapKey(tester, kConflictUseKey);
        expect(find.text(kConflictSeated), findsOneWidget);
        await tapKey(tester, kConflictUseKey);
        expect(find.byKey(kConflictScreenKey), findsNothing);
        expect(h.session.userId, 'user-saved');
        expect(h.accountChanges, 1);
      });

      testWidgets('conflito: ticket vencido refaz o link', (tester) async {
        final h = await openProfile(tester, size);
        h.api.linkScript
          ..add(fakeConflict())
          ..add(fakeConflict());
        h.api.switchScript.add(
          const AccountException(AccountFailure.invalidTicket, status: 401),
        );
        h.applyMe();
        await settle(tester);
        await tapKey(tester, kSavePromptSaveKey);
        await tapKey(tester, kConflictUseKey);
        expect(find.text(kConflictExpired), findsOneWidget);
        expect(h.api.calls.where((c) => c.startsWith('link')), hasLength(2));
        expect(h.session.userId, 'user-9');
      });

      testWidgets('excluir: só depois da caixa; excluindo; excluída', (
        tester,
      ) async {
        final h = await openProfile(tester, size);
        h.applyMe(google: true);
        await settle(tester);
        await tapKey(tester, kAccountDeleteKey);
        expect(find.byKey(kDeleteScreenKey), findsOneWidget);
        expect(find.text(kDeleteText), findsOneWidget);
        expectNotCutOff(tester, size);

        await tapKey(tester, kDeleteConfirmKey); // desligado
        expect(h.api.calls, isEmpty);

        h.api.holdDelete = Completer<void>();
        await tapKey(tester, kDeleteAckKey);
        await tapKey(tester, kDeleteConfirmKey);
        expect(find.text(kDeletingTitle), findsOneWidget);
        expect(find.text(kDeletingWait), findsOneWidget);
        expect(find.byKey(kDeleteConfirmKey), findsNothing);
        expectNotCutOff(tester, size);

        h.api.holdDelete!.complete();
        await settle(tester);
        expect(find.byKey(kDeletedScreenKey), findsOneWidget);
        expect(find.text(kDeletedTitle), findsOneWidget);
        expect(find.textContaining(formatDay(1800705600000)), findsOneWidget);
        expect(h.api.calls, <String>['delete:access-1:refresh-1']);
        expect(h.tokenStore.tokens, isNull);
        // nada é criado sem o toque
        expect(h.authApi.calls, isEmpty);
        expectNotCutOff(tester, size);

        h.platform.entry = StoreEntry.unavailable;
        await tapKey(tester, kStartOverKey);
        expect(find.byKey(kDeletedScreenKey), findsNothing);
        expect(h.authApi.guestCalls, 1);
      });

      testWidgets('excluir com compra não entregue avisa antes (M4-T40)', (
        tester,
      ) async {
        final h = await openProfile(
          tester,
          size,
          textScale: 1.3,
          harness: AccountHarness(hasUndeliveredPurchase: () async => true),
        );
        h.applyMe(google: true);
        await settle(tester);
        await tapKey(tester, kAccountDeleteKey);
        expect(
          find.byKey(const Key('delete-pending-purchase')),
          findsOneWidget,
        );
        expect(find.text(kDeletePendingPurchase), findsOneWidget);
        expectNotCutOff(tester, size);
      });

      testWidgets('com a cobrança abrindo não se exclui (SEC-R253-03)', (
        tester,
      ) async {
        final opening = ValueNotifier<bool>(true);
        final h = await openProfile(
          tester,
          size,
          textScale: 1.3,
          harness: AccountHarness(purchaseOpening: opening),
        );
        h.applyMe(google: true);
        await settle(tester);
        await tapKey(tester, kAccountDeleteKey);
        expect(find.text(kAccountWaitPurchase), findsOneWidget);
        await tapKey(tester, kDeleteAckKey);
        await tapKey(tester, kDeleteConfirmKey);
        await h.account.confirmDelete();
        expect(h.api.calls, isEmpty);
        expectNotCutOff(tester, size);

        opening.value = false;
        await settle(tester);
        expect(find.text(kAccountWaitPurchase), findsNothing);
        await tapKey(tester, kDeleteConfirmKey);
        expect(h.api.calls, hasLength(1));
      });

      testWidgets('com a cobrança abrindo não se troca de conta', (
        tester,
      ) async {
        final opening = ValueNotifier<bool>(false);
        final h = await openProfile(
          tester,
          size,
          harness: AccountHarness(purchaseOpening: opening),
        );
        h.api.linkScript.add(fakeConflict());
        h.applyMe();
        await settle(tester);
        await tapKey(tester, kSavePromptSaveKey);
        expect(find.byKey(kConflictScreenKey), findsOneWidget);
        opening.value = true;
        await settle(tester);
        expect(find.text(kAccountWaitPurchase), findsOneWidget);
        final before = List<String>.of(h.api.calls);
        await tapKey(tester, kConflictUseKey);
        await h.account.useSavedAccount();
        expect(h.api.calls, before);
        expectNotCutOff(tester, size);
      });

      testWidgets('excluir sem compra pendente não avisa', (tester) async {
        var asked = 0;
        final h = await openProfile(
          tester,
          size,
          harness: AccountHarness(
            hasUndeliveredPurchase: () async {
              asked++;
              return false;
            },
          ),
        );
        h.applyMe(google: true);
        await settle(tester);
        expect(asked, 0);
        await tapKey(tester, kAccountDeleteKey);
        expect(asked, 1);
        expect(find.byKey(const Key('delete-pending-purchase')), findsNothing);
      });

      testWidgets('excluir em mesa: "excluindo", termina sozinha', (
        tester,
      ) async {
        final h = await openProfile(tester, size);
        h.api.deleteScript.add(const DeletionReceipt(finished: false));
        h.applyMe(google: true);
        await settle(tester);
        await tapKey(tester, kAccountDeleteKey);
        await tapKey(tester, kDeleteAckKey);
        await tapKey(tester, kDeleteConfirmKey);
        expect(find.text(kDeletingTitle), findsOneWidget);
        expect(find.text(kDeletingAtTableText), findsOneWidget);
        expect(find.byKey(kStartOverKey), findsOneWidget);
        expectNotCutOff(tester, size);
      });

      testWidgets('excluir sem rede: oferece de novo; o voltar cancela', (
        tester,
      ) async {
        final h = await openProfile(tester, size);
        h.api.deleteScript.add(const AccountException(AccountFailure.network));
        h.applyMe(google: true);
        await settle(tester);
        await tapKey(tester, kAccountDeleteKey);
        await tapKey(tester, kDeleteAckKey);
        await tapKey(tester, kDeleteConfirmKey);
        expect(find.text(kDeleteFailedText), findsOneWidget);
        await tester.binding.handlePopRoute();
        await settle(tester);
        expect(find.byKey(kDeleteScreenKey), findsNothing);
        expect(h.session.status, AuthStatus.signedIn);
      });

      testWidgets('suspensa: aviso sem botão, conta mantida', (tester) async {
        final harness = AccountHarness();
        harness.authApi.script.add(
          const AuthException(AuthFailure.accountBanned, status: 403),
        );
        // a sessão gravada com access vencido: a abertura renova e recebe o 403
        harness.tokenStore.tokens = harness.tokenStore.tokens!.copyExpired();
        useScreen(tester, logical: size, dpr: 2);
        addTearDown(harness.account.dispose);
        await tester.pumpWidget(
          WidgetsApp(
            color: const Color(0xFF000000),
            pageRouteBuilder: <T>(settings, builder) => PageRouteBuilder<T>(
              settings: settings,
              pageBuilder: (context, a, b) => builder(context),
            ),
            home: AuthGate(
              session: harness.session,
              account: harness.account,
              child: const SizedBox.expand(),
            ),
          ),
        );
        await tester.runAsync(() async {
          try {
            await harness.session.accessToken();
          } on AuthException {
            // o estado diz o que houve
          }
        });
        await settle(tester);
        expect(find.text(kAccountBannedTitle), findsOneWidget);
        expect(find.byKey(kAuthNoticeActionKey), findsNothing);
        expect(harness.tokenStore.tokens, isNotNull);
        expect(harness.authApi.guestCalls, 0);
        expect(harness.api.calls, isEmpty);
        expectNotCutOff(tester, size);
      });

      testWidgets(
        'exclusão pedida pelo site: prazo, cancelar e excluir agora',
        (tester) async {
          final h = await openProfile(tester, size);
          h.applyMe(google: true, scheduledFor: 1798718400000);
          await settle(tester);
          expect(find.byKey(kScheduledScreenKey), findsOneWidget);
          expect(find.text(scheduledText(1798718400000)), findsOneWidget);
          expectNotCutOff(tester, size);

          await tapKey(tester, kScheduledNowKey);
          expect(find.byKey(kDeleteScreenKey), findsOneWidget);
          await tapKey(tester, kDeleteCancelKey);
          expect(find.byKey(kScheduledScreenKey), findsOneWidget);

          h.api.cancelScript.add(
            const AccountException(AccountFailure.network),
          );
          await tapKey(tester, kScheduledCancelKey);
          expect(find.text(kScheduledCancelFailed), findsOneWidget);
          await tapKey(tester, kScheduledCancelKey);
          expect(find.byKey(kScheduledScreenKey), findsNothing);
        },
      );

      testWidgets('texto 1,3: nenhum estado estoura', (tester) async {
        final h = await openProfile(tester, size, textScale: 1.3);
        h.api.linkScript.add(fakeConflict());
        h.applyMe();
        await settle(tester);
        expectNotCutOff(tester, size);
        await tapKey(tester, kSavePromptSaveKey);
        expectNotCutOff(tester, size);
        await tapKey(tester, kConflictKeepKey);
        await tapKey(tester, kAccountDeleteKey);
        expectNotCutOff(tester, size);
      });
    });
  }

  group('SEC-R243-06: renovação sem rede não vira sucesso calado', () {
    /// O próximo pedido da conta precisa renovar, e a rede falha.
    void dropRefresh(AccountHarness h, String access) {
      h.session.rejectAccess(access);
      h.authApi.script.add(const AuthException(AuthFailure.network));
    }

    testWidgets('na pergunta: continua aberta, com o recado e sem a nota', (
      tester,
    ) async {
      final h = await openProfile(tester, const Size(360, 640));
      h.applyMe();
      await settle(tester);
      dropRefresh(h, 'access-1');
      await tapKey(tester, kSavePromptSaveKey);
      expect(h.api.calls, isEmpty);
      expect(
        find.descendant(
          of: find.byKey(kSavePromptKey),
          matching: find.text(storeFailedText(StoreProvider.google)),
        ),
        findsOneWidget,
      );
      expect(h.tokenStore.notes, isEmpty);
    });

    testWidgets('no botão do Perfil: aparece o recado', (tester) async {
      final h = await openProfile(tester, const Size(360, 640));
      h.applyMe();
      await settle(tester);
      await tapKey(tester, kSavePromptLaterKey);
      dropRefresh(h, 'access-1');
      await tapKey(tester, kAccountSaveKey);
      expect(h.api.calls, isEmpty);
      expect(find.text(storeFailedText(StoreProvider.google)), findsOneWidget);
    });

    testWidgets('no conflito: a escolha continua na tela', (tester) async {
      final h = await openProfile(tester, const Size(360, 640));
      h.api.linkScript.add(fakeConflict());
      h.applyMe();
      await settle(tester);
      await tapKey(tester, kSavePromptSaveKey);
      dropRefresh(h, 'access-1');
      await tapKey(tester, kConflictUseKey);
      expect(find.byKey(kConflictScreenKey), findsOneWidget);
      expect(find.text(kConflictNetwork), findsOneWidget);
      expect(h.api.calls.where((c) => c.startsWith('switch')), isEmpty);
    });
  });

  testWidgets('sentado à mesa, as telas de conta esperam a volta', (
    tester,
  ) async {
    final h = await openProfile(tester, const Size(360, 640));
    h.applyMe(scheduledFor: 1798718400000, seated: true);
    await settle(tester);
    expect(find.byKey(kScheduledScreenKey), findsNothing);
    expect(h.api.calls, isEmpty); // nem o vínculo automático
    h.account.atTable = false;
    await settle(tester);
    expect(find.byKey(kScheduledScreenKey), findsOneWidget);
  });
}
