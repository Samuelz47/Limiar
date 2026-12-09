/// Relógio do servidor para os timers da mesa.
library;

import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../core/time/server_clock.dart';

/// O app sobrescreve com `HubClient.clock` (o mesmo relógio que o hub alimenta):
///
/// ```dart
/// ProviderScope(overrides: [serverClockProvider.overrideWithValue(hub.clock)], child: …)
/// ```
final serverClockProvider = Provider<ServerClock>(
  (ref) => throw UnimplementedError(
    'serverClockProvider: sobrescreva com HubClient.clock no ProviderScope',
  ),
);
