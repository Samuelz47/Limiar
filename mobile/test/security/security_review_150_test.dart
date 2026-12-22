/// Revisão do Security do #150 (guardas de release de anúncios, P-258), pós-merge (D-117), e decisão
/// da P-276: `docs/reviews/m4-150-151-security-review.md`.
///
/// - Os `SEC_R150_*` **documentam o comportamento atual** das guardas e devem ser **invertidos** pela
///   correção (P-276 e P-287). Os trechos de snapshot são os nomes medidos no app compilado.
/// - Os demais são propriedades que valem hoje. Os dois do grupo "código do app" fecham no CI, desde
///   já, o que o `--source` ainda não vê.
library;

import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';

/// O `--source` varre também `mobile/test`: aqui os nomes proibidos vão com `_` no meio, e [_n] o tira.
String _n(String name) => name.replaceAll('_', '');

/// As classes da lista de proibidos que o plugin de anúncios 9.3.0 mantém no snapshot de um app que
/// só usa Rewarded: aparecem com qualquer formato, então não provam nada (P-276).
final List<String> _keptBySdk = <String>[
  'AdManager_BannerAd',
  'Ad_Size',
  'Ad_WithView',
  'Anchored_AdaptiveBannerAdSize',
  'Fluid_AdManagerBannerAd',
  'Fluid_AdSize',
  'Inline_AdaptiveSize',
  'Native_AdOptions',
  'Native_TemplateStyle',
  'SmartBanner_AdSize',
].map(_n).toList();

/// O pacote do SDK, partido: o `--source` só aceita o nome inteiro nos dois gateways.
const String _sdk = 'package:google_'
    'mobile_ads';

/// Os métodos do canal do plugin que carregam um formato fora do escopo. O nome tem de chegar igual
/// ao lado nativo, então ele aparece no snapshot de quem usa o formato, e só nele.
final RegExp _channelLoads = RegExp(
  'loadBannerAd|loadAdManagerBannerAd|loadFluidAd|loadNativeAd|loadInterstitialAd|'
  'loadAdManagerInterstitialAd|loadRewardedInterstitialAd|loadAppOpenAd|'
  'MobileAds#startPreloading|MobileAds#pollAd',
);

String _tool(String name) {
  for (var d = Directory.current; d.path != d.parent.path; d = d.parent) {
    final f = File('${d.path}/tools/$name');
    if (f.existsSync()) return f.path;
  }
  throw StateError('tools/$name não encontrado');
}

ProcessResult _run(String tool, List<String> args) =>
    Process.runSync('bash', <String>[_tool(tool), ...args]);

Directory _tmp() {
  final dir = Directory.systemTemp.createTempSync('limiar-r150-');
  addTearDown(() => dir.deleteSync(recursive: true));
  return dir;
}

/// Uma pasta de app mínima para o `--source`.
Directory _source({
  String gateway = '',
  String kotlin = '',
  String swift = '',
}) {
  final dir = _tmp();
  void write(String path, String text) => File('${dir.path}/$path')
    ..createSync(recursive: true)
    ..writeAsStringSync(text);
  write('lib/core/ads/admob_gateway.dart', gateway);
  write('test/x.dart', '');
  write('android/app/src/main/kotlin/M.kt', kotlin);
  write('ios/Runner/M.swift', swift);
  return dir;
}

ProcessResult _checkSource(Directory dir) =>
    _run('check_ads_formats.sh', <String>['--source', dir.path]);

/// O `--binary` sobre um snapshot com estes trechos. Entre um texto e outro vai um byte `0x81`, como
/// no snapshot real (o fim do tamanho do próximo texto).
ProcessResult _checkBinary(List<String> strings) {
  final dir = _tmp();
  File('${dir.path}/lib/arm64-v8a/libapp.so')
    ..createSync(recursive: true)
    ..writeAsBytesSync(<int>[
      for (final s in strings) ...<int>[...ascii.encode(s), 0x81],
    ]);
  return _run('check_ads_formats.sh', <String>['--binary', dir.path]);
}

const List<String> _rewardedOnly = <String>['RewardedAd', 'loadRewardedAd'];

Iterable<File> _files(String dir) =>
    Directory(dir).listSync(recursive: true).whereType<File>();

void main() {
  group('P-276: o que a busca no binário enxerga', () {
    test('controle: só Rewarded passa', () {
      expect(_checkBinary(_rewardedOnly).exitCode, 0);
    });

    /// SEC-R150-01: o app real, só com Rewarded, é reprovado. Na correção: aprovado.
    test('SEC_R150_01_as_classes_que_o_sdk_mantem_reprovam_o_app', () {
      final r = _checkBinary(<String>[..._rewardedOnly, ..._keptBySdk]);
      expect(r.exitCode, 1); // SEC-R150-01
      for (final name in _keptBySdk) {
        expect('${r.stderr}'.split('\n'), contains(name)); // SEC-R150-01
      }
    });

    /// SEC-R150-03: carregar um intersticial pelo canal do plugin (`instanceManager.channel`), sem a
    /// classe, não deixa nome de classe. Na correção: os dois recusam.
    test(
        'SEC_R150_03_formato_pedido_pelo_canal_do_plugin_passa_nas_duas_buscas',
        () {
      const code = "import '$_sdk/src/ad_instance_manager.dart';\n"
          "f() => instanceManager.channel.invokeMethod('loadInterstitialAd');\n";
      expect(_checkSource(_source(gateway: code)).exitCode, 0); // SEC-R150-03
      expect(
        _checkBinary(<String>[..._rewardedOnly, 'loadInterstitialAd']).exitCode,
        0, // SEC-R150-03
      );
    });

    /// SEC-R150-04: o texto seguinte do snapshot pode começar por um byte legível, que o `strings`
    /// cola no nome, e a busca por linha inteira não o acha. Medido no x64:
    /// `AppOpenAdLoadCallbackR\x81`. Na correção: recusado.
    test('SEC_R150_04_nome_colado_no_texto_vizinho_escapa', () {
      final name = _n('AppOpen_AdLoadCallback');
      int run(String text) =>
          _checkBinary(<String>[..._rewardedOnly, text]).exitCode;
      expect(run(name), 1); // controle: sozinho é achado
      expect(run('${name}R'), 0); // SEC-R150-04
    });
  });

  group('código do app', () {
    /// SEC-R150-02: anúncio pedido direto ao SDK nativo, em Kotlin ou Swift. A busca no binário não
    /// olha o dex nem o executável (o plugin leva todas as classes), então só o `--source` poderia
    /// pegar. Na correção: recusado.
    test('SEC_R150_02_anuncio_pedido_pelo_codigo_nativo_passa_no_source', () {
      final kotlin = _source(
        kotlin: _n(
          'import com.google.android.gms.ads.interstitial.Interstitial_Ad\n'
          'fun f() = Interstitial_Ad.load(c, "x", r, cb)\n',
        ),
      );
      final swift = _source(
        swift: 'import GoogleMobileAds\n'
            'let b = BannerView(adSize: AdSizeBanner)\n',
      );
      expect(_checkSource(kotlin).exitCode, 0); // SEC-R150-02
      expect(_checkSource(swift).exitCode, 0); // SEC-R150-02
    });

    test('o código nativo do app não usa o SDK de anúncios', () {
      final hits = <String>[];
      for (final f in <File>[
        ..._files('android/app/src'),
        ..._files('ios/Runner'),
      ]) {
        // gerado pelo Flutter: registra o plugin, não pede anúncio
        if (f.path.contains('GeneratedPluginRegistrant.')) continue;
        final text = latin1.decode(f.readAsBytesSync());
        // a única citação aceita é a chave do ID de app no manifesto
        final rest = text.replaceAll(
          'com.google.android.gms.ads.APPLICATION_ID',
          '',
        );
        if (rest.contains(
          RegExp('com.google.android.gms.ads|GoogleMobileAds'),
        )) {
          hits.add(f.path);
        }
      }
      expect(hits, isEmpty);
    });

    test('o Dart do app não fala com o canal nem com o interior do plugin', () {
      final hits = <String>[];
      for (final f in _files('lib')) {
        if (!f.path.endsWith('.dart')) continue;
        final text = f.readAsStringSync();
        if (text.contains('$_sdk/src/') ||
            text.contains('instanceManager') ||
            text.contains(_channelLoads)) {
          hits.add(f.path);
        }
      }
      expect(hits, isEmpty);
    });
  });

  group('check_release_defines.sh', () {
    const args = <String>[
      '--dart-define=FLAVOR=prod',
      '--dart-define=SERVER_URL=https://api.example.test',
      '--dart-define=ADMOB_REWARDED_ANDROID=ca-app-pub-1111111111111111/2222222222',
      '--dart-define=ADMOB_REWARDED_IOS=ca-app-pub-1111111111111111/3333333333',
    ];
    ProcessResult check(List<String> extra) =>
        _run('check_release_defines.sh', <String>[...args, ...extra]);

    test('nome de arquivo com vírgula é recusado mesmo que o arquivo exista',
        () {
      // O Flutter leria `a.json` e `b.json`; o guarda abriria `a.json,b.json`.
      final f = File('${_tmp().path}/a.json,b.json')..writeAsStringSync('{}');
      expect(check(<String>['--dart-define-from-file=${f.path}']).exitCode, 1);
      final ok = File('${_tmp().path}/a.json')..writeAsStringSync('{}');
      expect(check(<String>['--dart-define-from-file=${ok.path}']).exitCode, 0);
    });

    test('nenhuma recusa das formas não aceitas imprime o valor', () {
      final dir = _tmp();
      final env = File('${dir.path}/r.env')
        ..writeAsStringSync('ACCESS_TOKEN=segredo-xyz\n');
      final json = File('${dir.path}/r.json')
        ..writeAsStringSync('{"ACCESS_TOKEN":"segredo-xyz",');
      for (final extra in <List<String>>[
        <String>['-DACCESS_TOKEN=segredo-xyz'],
        <String>['-D', 'ACCESS_TOKEN=segredo-xyz'],
        <String>['--dart-defines=ACCESS_TOKEN=segredo-xyz'],
        <String>['--DartDefines=segredo-xyz'],
        <String>['-Pdart-defines=segredo-xyz'],
        <String>['--android-project-arg', 'a=1,dart-defines=segredo-xyz'],
        <String>['--extra-front-end-options=-DACCESS_TOKEN=segredo-xyz'],
        <String>['--dart-define-from-file=${env.path}'],
        <String>['--dart-define-from-file=${json.path}'],
        <String>['--dart-define=SERVER_URL=http://segredo-xyz'],
      ]) {
        final r = check(extra);
        expect(r.exitCode, 1, reason: '$extra');
        expect('${r.stdout}${r.stderr}', isNot(contains('segredo-xyz')));
      }
    });
  });
}
