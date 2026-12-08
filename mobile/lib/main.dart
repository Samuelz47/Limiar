import 'package:flutter/widgets.dart';
import 'package:flutter/services.dart';

import 'app/flavor.dart';
import 'app/limiar_app.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  await SystemChrome.setPreferredOrientations(kAllowedOrientations);
  runApp(LimiarApp(flavor: Flavor.current));
}
