import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/features/rewards/rewards_api.dart';

/// `nextResetUtc` dos status de teste: 2026-12-19T00:00Z.
final int kRewardsResetMs = DateTime.utc(2026, 12, 19).millisecondsSinceEpoch;

RewardsStatus status({
  bool claimed = false,
  int streak = 3,
  int balance = 3150,
  int adsUsed = 1,
  int? nextAvailableAt,
}) =>
    RewardsStatus(
      dailyLogin: DailyLoginStatus(
        claimedToday: claimed,
        streakDay: streak,
        nextAmount: 300,
      ),
      ads: AdsStatus(
        usedToday: adsUsed,
        max: 3,
        amount: 300,
        nextAvailableAt: nextAvailableAt,
      ),
      nextResetEpochMs: kRewardsResetMs,
      balance: balance,
    );

class FakeRewardsApi implements RewardsApi {
  final List<Object> statuses = <Object>[];
  final List<ClaimOutcome> claims = <ClaimOutcome>[];
  int statusCalls = 0;
  int claimCalls = 0;
  Completer<void>? holdClaim;

  @override
  Future<RewardsStatus> status() async {
    statusCalls++;
    final item = statuses.length > 1 ? statuses.removeAt(0) : statuses.first;
    if (item is Exception) throw item;
    return item as RewardsStatus;
  }

  @override
  Future<ClaimOutcome> claim() async {
    claimCalls++;
    final gate = holdClaim;
    if (gate != null) await gate.future;
    return claims.removeAt(0);
  }
}

/// Raiz de teste: `MediaQuery` da tela de teste e a `PixelGrid`.
Widget screenHarness(Widget screen) => Directionality(
      textDirection: TextDirection.ltr,
      child: Builder(
        builder: (context) => MediaQuery.fromView(
          view: View.of(context),
          child: PixelGrid(child: screen),
        ),
      ),
    );
