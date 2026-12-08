import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import 'flavor.dart';

/// Orientacoes permitidas: somente retrato (docs/05 §4).
const List<DeviceOrientation> kAllowedOrientations = <DeviceOrientation>[
  DeviceOrientation.portraitUp,
];

class LimiarApp extends StatelessWidget {
  const LimiarApp({super.key, this.flavor = Flavor.dev});

  final Flavor flavor;

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'Limiar',
      debugShowCheckedModeBanner: false,
      theme: ThemeData(useMaterial3: true, brightness: Brightness.dark),
      home: Scaffold(
        body: Center(
          child: Text(
            flavor == Flavor.prod ? 'Limiar' : 'Limiar (${flavor.name})',
          ),
        ),
      ),
    );
  }
}
