/// Revisão do Security do #135 (M4-T30: botão `Privacidade dos anúncios` e guardas de release),
/// pós-merge (D-109): `docs/reviews/m4-135-137-security-review.md`.
///
/// - Os testes `SEC_R135_*` foram **invertidos** pela correção das guardas (P-258): provam que a
///   guarda recusa o que antes passava.
/// - Os demais são propriedades que o #135 tem de manter. O UMP é o código Dart real do plugin sobre
///   um canal simulado, sem importar o SDK de anúncios.
library;

import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/core/ads/consent_gateway.dart';
import 'package:limiar/core/ads/rewarded_service.dart';
import 'package:limiar/features/profile/profile_screen.dart';

import '../support/ads_fakes.dart';
import '../support/rewards_fakes.dart' show screenHarness;

const String _ads = 'plugins.flutter.io/google_mobile_ads';
const String _ump = '$_ads/ump';
const StandardMethodCodec _codec = StandardMethodCodec();

/// O que o formulário de opções faz quando o app o pede.
enum _Form { closes, fails, neverReturns }

class _NativeSdk {
  _NativeSdk() {
    final m = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    m.setMockMessageHandler(_ump, _onUmp);
    m.setMockMessageHandler(_ads, (ByteData? _) async {
      adsCalls++;
      return _codec.encodeSuccessEnvelope(null);
    });
  }

  final List<String> calls = <String>[];
  int adsCalls = 0;
  int requirement = 1;
  _Form form = _Form.closes;

  int count(String suffix) => calls.where((c) => c.endsWith(suffix)).length;

  Future<ByteData?> _onUmp(ByteData? message) async {
    final bytes = message!.buffer.asUint8List(message.offsetInBytes);
    final method = utf8.decode(bytes.sublist(2, 2 + bytes[1]));
    calls.add(method);
    if (method.endsWith('#getPrivacyOptionsRequirementStatus')) {
      return _codec.encodeSuccessEnvelope(requirement);
    }
    if (method.endsWith('#showPrivacyOptionsForm')) {
      switch (form) {
        case _Form.closes:
          break;
        case _Form.fails:
          return _codec.encodeErrorEnvelope(code: '3', message: 'sem form');
        case _Form.neverReturns:
          return Completer<ByteData?>().future;
      }
    }
    return _codec.encodeSuccessEnvelope(null);
  }

  void dispose() {
    final m = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    m.setMockMessageHandler(_ump, null);
    m.setMockMessageHandler(_ads, null);
  }
}

/// Exige as opções, mas falha ao abri-las (canal ausente, erro que o gateway não previu).
class _OpenThrows extends FakeConsentGateway {
  _OpenThrows() {
    optionsRequired = true;
  }

  @override
  Future<void> showPrivacyOptions() async =>
      throw PlatformException(code: 'ump');
}

String _tool(String name) {
  for (var d = Directory.current; d.path != d.parent.path; d = d.parent) {
    final f = File('${d.path}/tools/$name');
    if (f.existsSync()) return f.path;
  }
  throw StateError('tools/$name não encontrado');
}

ProcessResult _run(String tool, List<String> args) =>
    Process.runSync('bash', <String>[_tool(tool), ...args]);

const String _prod = '--dart-define=FLAVOR=prod';
const String _android =
    '--dart-define=ADMOB_REWARDED_ANDROID=ca-app-pub-1111111111111111/2222222222';
const String _ios =
    '--dart-define=ADMOB_REWARDED_IOS=ca-app-pub-1111111111111111/3333333333';
const String _server = '--dart-define=SERVER_URL=https://api.example.test';
const String _storeId = '--dart-define=APP_STORE_ID=1234567890';

/// Vendedor fictício: o release recusa os dois (D-265).
const String _document = '--dart-define=SELLER_DOCUMENT=111.111.111-11';
const String _address = '--dart-define=SELLER_ADDRESS=Rua Ficticia, 0';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  group('#135: botão de privacidade com o UMP real', () {
    late _NativeSdk sdk;
    late FakeAdsApi api;
    late FakeAdGateway gateway;
    setUp(() {
      sdk = _NativeSdk();
      api = FakeAdsApi();
      gateway = FakeAdGateway();
    });
    tearDown(() => sdk.dispose());

    Future<void> pump(WidgetTester tester) async {
      final RewardedService service = fakeRewarded(
        api,
        gateway,
        consent: UmpConsentGateway(flavor: Flavor.prod),
      );
      await tester.pumpWidget(
        screenHarness(Center(child: AdPrivacyButton(service: service))),
      );
      await tester.pumpAndSettle();
    }

    testWidgets('o toque só abre as opções: nem consentimento, nem anúncio', (
      tester,
    ) async {
      await pump(tester);
      await tester.tap(find.text(kAdPrivacyLabel));
      await tester.pumpAndSettle();
      expect(sdk.count('#showPrivacyOptionsForm'), 1);
      expect(sdk.count('#loadAndShowConsentFormIfRequired'), 0);
      expect(sdk.adsCalls, 0);
      expect(api.openCalls, 0);
      expect(gateway.calls, isEmpty);
    });

    testWidgets('a escolha muda a exigência: o botão some', (tester) async {
      await pump(tester);
      sdk.requirement = 0;
      await tester.tap(find.text(kAdPrivacyLabel));
      await tester.pumpAndSettle();
      // depois da correção da SEC-R142-02 o requisito ainda é relido ao fechar o formulário
      expect(find.text(kAdPrivacyLabel), findsNothing);
    });

    testWidgets('o gateway lança ao abrir: a tela não cai', (tester) async {
      final service = fakeRewarded(api, gateway, consent: _OpenThrows());
      await tester.pumpWidget(
        screenHarness(Center(child: AdPrivacyButton(service: service))),
      );
      await tester.pumpAndSettle();
      await tester.tap(find.text(kAdPrivacyLabel));
      await tester.pumpAndSettle();
      expect(tester.takeException(), isNull);
      expect(find.text(kAdPrivacyLabel), findsOneWidget);
    });

    for (final form in <_Form>[_Form.fails, _Form.neverReturns]) {
      testWidgets('formulário ${form.name}: a tela segue utilizável', (
        tester,
      ) async {
        sdk.form = form;
        await pump(tester);
        await tester.tap(find.text(kAdPrivacyLabel));
        await tester.pumpAndSettle();
        expect(tester.takeException(), isNull);
        expect(find.text(kAdPrivacyLabel), findsOneWidget);
        await tester.tap(find.text(kAdPrivacyLabel)); // ainda responde
        await tester.pumpAndSettle();
        expect(sdk.count('#showPrivacyOptionsForm'), 2);
        // sair da tela com o formulário pendente não lança
        await tester.pumpWidget(const SizedBox.shrink());
        await tester.pumpAndSettle();
        expect(tester.takeException(), isNull);
      });
    }
  });

  group('#135: guardas de release', () {
    test('controle: os argumentos certos passam', () {
      expect(
        _run('check_release_defines.sh', <String>[
          _prod,
          _server,
          _android,
          _ios,
          _storeId,
        ]).exitCode,
        0,
      );
    });

    /// SEC-R135-01: o `flutter build` também aceita `-D`, `--dart-defines`, `--DartDefines` e
    /// arquivo `.env`, e o último define vence. O guarda recusa o que não lê.
    test('SEC_R135_01_define_por_outra_forma_e_recusado', () {
      final dir = Directory.systemTemp.createTempSync('limiar-r135-');
      addTearDown(() => dir.deleteSync(recursive: true));
      final env = File('${dir.path}/release.env')
        ..writeAsStringSync('ACCESS_TOKEN=abc\n');
      for (final extra in <List<String>>[
        <String>['-DFLAVOR=dev'],
        <String>['-D', 'FLAVOR=dev'],
        <String>['-D', 'ACCESS_TOKEN=abc'],
        <String>['--dart-defines=FLAVOR=dev'],
        <String>['--DartDefines=FLAVOR=dev'],
        <String>[
          '-DADMOB_REWARDED_ANDROID=ca-app-pub-3940256099942544/5224354917',
        ],
        <String>['--dart-define-from-file=${env.path}'],
        // No Android, o que vai por `-P` entra no Gradle depois dos defines.
        <String>['-Pdart-defines=RkxBVk9SPWRldg=='],
        <String>['--android-project-arg=admobAppId=x,dart-defines=x'],
        <String>['--extra-front-end-options=-DFLAVOR=dev'],
      ]) {
        final r = _run('check_release_defines.sh', <String>[
          _prod,
          _server,
          _android,
          _ios,
          _storeId,
          ...extra,
        ]);
        expect(r.exitCode, 1, reason: '$extra');
      }
    });

    test(
      'D_265: CPF e endereço no build são recusados, sem imprimir o valor',
      () {
        final dir = Directory.systemTemp.createTempSync('limiar-d265-');
        addTearDown(() => dir.deleteSync(recursive: true));
        final json = File('${dir.path}/d.json')
          ..writeAsStringSync('{"SELLER_ADDRESS":"Rua Ficticia, 0"}');
        for (final extra in <String>[
          _document,
          _address,
          '--dart-define-from-file=${json.path}',
        ]) {
          final r = _run('check_release_defines.sh', <String>[
            _prod,
            _server,
            _android,
            _ios,
            _storeId,
            extra,
          ]);
          expect(r.exitCode, 1, reason: extra);
          final out = '${r.stdout}${r.stderr}';
          expect(out, contains('D-265'), reason: extra);
          expect(out, isNot(contains('111.111.111-11')));
          expect(out, isNot(contains('Rua Ficticia')));
        }
      },
    );

    test('nenhuma recusa imprime o token nem o ID do bloco', () {
      final dir = Directory.systemTemp.createTempSync('limiar-r135-');
      addTearDown(() => dir.deleteSync(recursive: true));
      final json = File('${dir.path}/d.json')
        ..writeAsStringSync('{"ACCESS_TOKEN":"segredo-xyz"}');
      for (final args in <List<String>>[
        <String>[
          _prod,
          _server,
          _android,
          _ios,
          _storeId,
          '--dart-define=ACCESS_TOKEN=segredo-xyz',
        ],
        <String>[
          _prod,
          _server,
          _android,
          _ios,
          _storeId,
          '--dart-define-from-file=${json.path}',
        ],
        <String>[
          _prod,
          _server,
          _android,
          '--dart-define=ADMOB_REWARDED_IOS=segredo-xyz',
          _storeId,
        ],
      ]) {
        final r = _run('check_release_defines.sh', args);
        expect(r.exitCode, 1);
        expect('${r.stdout}${r.stderr}', isNot(contains('segredo-xyz')));
      }
    });

    /// SEC-R135-02: com `--obfuscate` (ou sem o `strings` na máquina) não há nome de classe para
    /// achar. A guarda exige ver `RewardedAd` no snapshot (controle positivo).
    test('SEC_R135_02_binario_ofuscado_e_recusado', () {
      final dir = Directory.systemTemp.createTempSync('limiar-r135-');
      addTearDown(() => dir.deleteSync(recursive: true));
      final lib = File('${dir.path}/lib/arm64-v8a/libapp.so')
        ..createSync(recursive: true)
        ..writeAsStringSync('nomesOfuscados\naBcDeFgH\n');
      File('${dir.path}/AndroidManifest.xml')
          .writeAsStringSync('ca-app-pub-1111111111111111~2222222222\n');
      final args = <String>['--binary', dir.path, '--release'];
      final r = _run('check_ads_formats.sh', args);
      expect(r.exitCode, 1);
      expect(r.stdout, isNot(contains('ok')));
      expect(r.stderr, contains('RewardedAd não aparece'));
      // controle: o mesmo pacote, com o nome visível, passa
      lib.writeAsStringSync('RewardedAd\nloadRewardedAd\n');
      expect(_run('check_ads_formats.sh', args).exitCode, 0);
      // argumento desconhecido não pula a conferência do release em silêncio
      expect(
        _run('check_ads_formats.sh', <String>[
          '--binary',
          dir.path,
          '--Release',
        ]).exitCode,
        2,
      );
    });
  });
}
