import 'package:flutter/widgets.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/wallet_store.dart';
import 'package:limiar/features/shop/shop_api.dart';
import 'package:limiar/features/shop/shop_controller.dart';
import 'package:limiar/features/table/layout/opponent_seat.dart';
import 'package:limiar/features/table/state/table_state.dart';

import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart';

/// DoD da M4-T10 (`docs/06`): comprar → equipar → entrar na mesa → o verso aparece para o outro
/// cliente. O servidor (falso) é a única fonte do `cardBackSku` que o cliente B recebe; o A só
/// envia as intenções de comprar e equipar.
void main() {
  testWidgets('A compra e equipa back_waves; B vê o verso de A na mesa', (
    tester,
  ) async {
    // --- cliente A: compra e equipa pela loja
    final server = FakeShopServer(balance: 3150);
    final clientA = authedFor(server);
    final equippedA = EquippedStore();
    final walletA = WalletStore(api: ProfileApi(clientA));
    final shopA = ShopController(
      api: ShopApi(clientA),
      equipped: equippedA,
      wallet: walletA,
    );
    addTearDown(() {
      shopA.dispose();
      walletA.dispose();
      equippedA.dispose();
    });
    await shopA.load();
    await shopA.buy('back_waves');
    await shopA.equip('back_waves');
    expect(server.equipped['card_back'], 'back_waves');
    expect(shopA.balance, 650);

    // --- cliente B: a mesa vem do servidor; o oponente A (assento não-local) leva o verso que
    // a projeção do servidor lhe atribui.
    final base = hitOrStayState();
    final seats = base.view.seats.toList();
    final opp = seats.indexWhere((s) => s.isYou != true && s.cards != null);
    expect(opp, isNonNegative);
    final o = seats[opp];
    seats[opp] = SeatDto(
      seat: o.seat,
      status: o.status,
      playerId: o.playerId,
      displayName: o.displayName,
      avatarSku: o.avatarSku,
      cardBackSku: server.cardBackSkuOnTable,
      stack: o.stack,
      roundContrib: o.roundContrib,
      handContrib: o.handContrib,
      afkStrikes: o.afkStrikes,
      isYou: o.isYou,
      cards: o.cards,
    );
    final stateB = base.copyWith(view: base.view.copyWith(seats: seats));

    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    await tester.pumpWidget(
      tableHarness(state: stateB, clock: clockFor(stateB)),
    );
    await settleImages(tester);

    final backs = tester
        .widgetList<SeatCardTile>(find.byType(SeatCardTile))
        .where((c) => c.value == null && c.backSku == 'back_waves');
    expect(backs, isNotEmpty, reason: 'B deve ver o verso Ondas de A');
    // as cartas viradas dos outros oponentes continuam com o verso padrão
    expect(
      tester
          .widgetList<SeatCardTile>(find.byType(SeatCardTile))
          .any((c) => c.value == null && c.backSku == 'back_plain'),
      isTrue,
    );
  });
}
