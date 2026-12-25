import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter/services.dart';

import 'app/bootstrap.dart';
import 'app/flavor.dart';
import 'app/licenses.dart';
import 'app/limiar_app.dart';
import 'features/table/fx/juice_settings.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  await SystemChrome.setPreferredOrientations(kAllowedOrientations);
  registerFontLicenses();
  // Antes do 1º quadro, para nada tocar nem animar com o ajuste errado (P-45).
  final settings = JuiceSettingsStore();
  await settings.load();
  final services = buildServices(Flavor.current);
  // O HubClient reconecta sozinho (e pede o token a cada tentativa: é aí que a conta guest nasce
  // no 1º acesso); o lobby mostra o erro se um comando falhar.
  unawaited(services.hub?.start());
  runApp(
    LimiarApp(
      flavor: Flavor.current,
      hub: services.hub,
      auth: services.auth,
      rest: services.rest,
      rewarded: services.rewarded,
      settings: settings,
      account: services.account,
      purchases: services.purchases,
    ),
  );
}
