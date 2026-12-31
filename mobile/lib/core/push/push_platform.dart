/// Push do aparelho por canal próprio (S1-T13, `03` §3.11.3): permissão, token e toque no aviso.
/// Sem configuração no build, tudo aqui responde "indisponível", sem erro.
library;

import 'dart:async';

import 'package:flutter/services.dart';

enum PushPermission {
  /// Build sem push, ou plataforma sem o canal.
  unavailable,
  notDetermined,
  denied,
  granted,
}

/// O que o sistema avisa. Sem conteúdo: o app busca o que precisa.
enum PushEvent {
  /// Tocaram numa notificação; ver [PushPlatform.takeTap].
  tapped,

  /// Chegou um aviso com o app aberto (nada aparece na tela).
  received,
  tokenChanged,
}

class PushDeviceToken {
  const PushDeviceToken._(this.value, this.environment);

  final String value;

  /// `production` ou `sandbox`, como o servidor espera.
  final String environment;

  /// Null se o aparelho mandou algo fora do formato que o servidor aceita.
  static PushDeviceToken? parse(Object? raw) {
    if (raw is! Map) return null;
    final value = raw['token'];
    final environment = raw['environment'];
    return value is String &&
            _format.hasMatch(value) &&
            (environment == 'production' || environment == 'sandbox')
        ? PushDeviceToken._(value, environment as String)
        : null;
  }

  static final _format = RegExp(r'^[!-~]{1,4096}$');

  /// Sem o token: ele nunca vai para log.
  @override
  String toString() => 'PushDeviceToken($environment)';
}

abstract interface class PushPlatform {
  /// Um ouvinte por vez; null desliga.
  void listen(void Function(PushEvent event)? onEvent);

  Future<PushPermission> permission();

  /// Mostra o pedido do sistema. Só por toque do jogador.
  Future<PushPermission> requestPermission();
  Future<bool> openSettings();

  /// Null: sem push neste build, ou o provedor não respondeu.
  Future<PushDeviceToken?> token();

  /// Faz o token atual parar de receber neste aparelho.
  Future<bool> deleteToken();

  /// Dados crus do último toque, uma vez só, inclusive o que abriu o app. Validar com
  /// `parsePushInvite`.
  Future<Object?> takeTap();
}

const MethodChannel kPushChannel = MethodChannel('limiar/push');

class ChannelPushPlatform implements PushPlatform {
  const ChannelPushPlatform();

  /// Sem rede, a Apple e o Google podem nunca responder. Um token atrasado chega por
  /// [PushEvent.tokenChanged].
  static const _providerTimeout = Duration(seconds: 20);

  @override
  void listen(void Function(PushEvent event)? onEvent) {
    kPushChannel.setMethodCallHandler(
      onEvent == null
          ? null
          : (call) async {
              final event = PushEvent.values.asNameMap()[call.method];
              if (event != null) onEvent(event);
            },
    );
  }

  @override
  Future<PushPermission> permission() => _permission('permission');

  @override
  Future<PushPermission> requestPermission() =>
      _permission('requestPermission');

  @override
  Future<bool> openSettings() async => await _invoke('openSettings') == true;

  @override
  Future<PushDeviceToken?> token() async =>
      PushDeviceToken.parse(await _invoke('token', timeout: _providerTimeout));

  @override
  Future<bool> deleteToken() async =>
      await _invoke('deleteToken', timeout: _providerTimeout) == true;

  @override
  Future<Object?> takeTap() => _invoke('takeTap');

  Future<PushPermission> _permission(String method) async =>
      PushPermission.values.asNameMap()[await _invoke(method)] ??
      PushPermission.unavailable;

  /// Falha do canal vira null: o texto do erro nativo não sobe.
  static Future<Object?> _invoke(String method, {Duration? timeout}) async {
    try {
      final reply = kPushChannel.invokeMethod<Object?>(method);
      return await (timeout == null ? reply : reply.timeout(timeout));
    } on TimeoutException {
      return null;
    } on PlatformException {
      return null;
    } on MissingPluginException {
      return null;
    }
  }
}

final _uuid = RegExp(
  r'^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$',
);
const _emptyUuid = '00000000-0000-0000-0000-000000000000';

/// `inviteId` de uma carga com exatamente `type` e `inviteId` (PUSH-06). Qualquer outra coisa é null.
String? parsePushInvite(Object? payload) {
  if (payload is! Map || payload.length != 2 || payload['type'] != 'invite') {
    return null;
  }
  final id = payload['inviteId'];
  return id is String && _uuid.hasMatch(id) && id != _emptyUuid ? id : null;
}
