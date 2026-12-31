/// Folha de compartilhar do sistema (S1-T8), por canal próprio: só texto, sem dependência.
library;

import 'package:flutter/services.dart';

/// Abre a folha com o texto. `false`: o aparelho não abriu.
typedef ShareText = Future<bool> Function(String text);

const MethodChannel kShareChannel = MethodChannel('limiar/share');

Future<bool> openShareSheet(String text) async {
  try {
    return await kShareChannel.invokeMethod<bool>('text', text) ?? false;
  } on PlatformException {
    return false;
  } on MissingPluginException {
    return false;
  }
}
