/// Sinal de idade da loja (M4-T43, `docs/05` §4.9, D-213): Play Age Signals no Android, Declared Age
/// Range no iOS, por um canal nativo do próprio app (sem pacote no `pubspec`).
///
/// A ponte devolve só `adult`, `minor` ou `none`: a faixa de idade não chega ao Dart. Qualquer falha
/// vira [AgeSignal.none], sem detalhe, porque a mensagem da plataforma pode trazer dado do jogador.
/// **Nada aqui vai para log nem para o disco.**
library;

import 'package:flutter/services.dart';

enum AgeSignal {
  /// 18 anos ou mais.
  adult,

  /// Menor de 18.
  minor,

  /// A loja não informou.
  none;

  static AgeSignal parse(Object? raw) => switch (raw) {
        'adult' => adult,
        'minor' => minor,
        _ => none,
      };
}

abstract interface class AgeSignalSource {
  /// Pergunta à loja. Pode abrir uma tela do sistema e demorar; quem limita o tempo é o
  /// `AgeController`.
  Future<AgeSignal> check();
}

const String kAgeSignalChannelName = 'tech.mastsoft.limiar/age_signal';

class ChannelAgeSignalSource implements AgeSignalSource {
  const ChannelAgeSignalSource({
    MethodChannel channel = const MethodChannel(kAgeSignalChannelName),
  }) : _channel = channel;

  final MethodChannel _channel;

  @override
  Future<AgeSignal> check() async {
    try {
      return AgeSignal.parse(await _channel.invokeMethod<String>('check'));
    } on Object {
      return AgeSignal.none;
    }
  }
}

/// Resposta fixa de `AGE_SIGNAL_FAKE` (só `dev` e `staging`).
class FixedAgeSignalSource implements AgeSignalSource {
  const FixedAgeSignalSource(this.signal);

  final AgeSignal signal;

  @override
  Future<AgeSignal> check() async => signal;
}
