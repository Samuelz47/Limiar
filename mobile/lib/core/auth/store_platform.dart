/// Ponte com o perfil da loja (M4-T34, `docs/05` §4.8.5, D-209): Google Play Games no Android, Game
/// Center no iOS, por um canal nativo do próprio app (sem pacote no `pubspec`).
///
/// Só a **prova** atravessa o canal (`03` §3.8.1 e §3.8.2), repassada como veio ao servidor: nada de
/// nome, foto ou id em claro para o resto do app, e nada disso vai para log. Toda chamada tem prazo, e
/// qualquer falha vira "loja indisponível": a entrada nunca trava a abertura (o jogador segue como
/// convidado).
library;

import 'dart:async';

import 'package:flutter/services.dart';

/// Loja do aparelho. O `path` é o `{provider}` das rotas (`03` §3.8.3).
enum StoreProvider {
  google(
    path: 'google',
    serviceName: 'Google Play Games',
    shortName: 'Play Games',
    platform: 'Android',
  ),
  apple(
    path: 'apple',
    serviceName: 'Game Center',
    shortName: 'Game Center',
    platform: 'Apple',
  );

  const StoreProvider({
    required this.path,
    required this.serviceName,
    required this.shortName,
    required this.platform,
  });

  final String path;

  /// Nome do serviço nos textos (nunca abreviado nem traduzido: `docs/05` §4.8).
  final String serviceName;

  /// Nome que cabe num botão.
  final String shortName;

  /// "Em outro aparelho …".
  final String platform;
}

enum StoreEntry {
  /// O sistema diz que há um jogador na loja.
  signedIn,

  /// O jogador não entrou (recusou, ou o perfil está desligado).
  declined,

  /// Sem loja neste build ou aparelho, ou ela não respondeu a tempo.
  unavailable,
}

abstract interface class StorePlatform {
  StoreProvider get provider;

  /// Resultado da entrada automática do sistema. Não abre tela do app.
  Future<StoreEntry> signedIn();

  /// Pede a entrada ao sistema (toque no botão). Pode abrir a tela do próprio sistema.
  Future<StoreEntry> signIn();

  /// Prova do `03` §3.8, ou `null` se a loja não a deu. Cada prova serve para um pedido.
  Future<Map<String, Object>?> proof();
}

/// Prazo das chamadas sem tela (`docs/05` §4.8.1).
const Duration kStoreSilentTimeout = Duration(seconds: 10);

/// Prazo do pedido de entrada pelo botão: há uma tela do sistema e o jogador pode estar digitando.
const Duration kStoreSignInTimeout = Duration(minutes: 2);

const String kStoreChannelName = 'tech.mastsoft.limiar/store_account';

class ChannelStorePlatform implements StorePlatform {
  ChannelStorePlatform(
    this.provider, {
    MethodChannel channel = const MethodChannel(kStoreChannelName),
    this.silentTimeout = kStoreSilentTimeout,
    this.signInTimeout = kStoreSignInTimeout,
  }) : _channel = channel;

  @override
  final StoreProvider provider;
  final MethodChannel _channel;
  final Duration silentTimeout;
  final Duration signInTimeout;

  @override
  Future<StoreEntry> signedIn() => _entry('signedIn', silentTimeout);

  @override
  Future<StoreEntry> signIn() => _entry('signIn', signInTimeout);

  Future<StoreEntry> _entry(String method, Duration timeout) async {
    try {
      final raw =
          await _channel.invokeMethod<String>(method).timeout(timeout);
      return switch (raw) {
        'signedIn' => StoreEntry.signedIn,
        'declined' => StoreEntry.declined,
        _ => StoreEntry.unavailable,
      };
    } on Object {
      return StoreEntry.unavailable;
    }
  }

  @override
  Future<Map<String, Object>?> proof() async {
    try {
      final raw = await _channel
          .invokeMapMethod<String, Object?>('proof')
          .timeout(silentTimeout);
      if (raw == null || raw.isEmpty) return null;
      final out = <String, Object>{};
      for (final e in raw.entries) {
        final v = e.value;
        if (v == null) return null; // prova pela metade não vai ao servidor
        out[e.key] = v;
      }
      return out;
    } on Object {
      // Sem detalhe: a mensagem da plataforma pode trazer dado do jogador.
      return null;
    }
  }
}
