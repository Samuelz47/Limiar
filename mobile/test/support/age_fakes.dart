import 'dart:async';

import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_signal.dart';

/// Loja falsa: cada pedido fica pendente até o teste responder.
class FakeAgeSource implements AgeSignalSource {
  final List<Completer<AgeSignal>> requests = <Completer<AgeSignal>>[];

  @override
  Future<AgeSignal> check() {
    final c = Completer<AgeSignal>();
    requests.add(c);
    return c.future;
  }

  /// Responde o pedido [index] (padrão: o último).
  void answer(AgeSignal signal, [int? index]) =>
      requests[index ?? requests.length - 1].complete(signal);
}

/// Checagem que libera na hora, para testes de outras telas.
AgeController openAge() => AgeController(
      source: const FixedAgeSignalSource(AgeSignal.none),
    );
