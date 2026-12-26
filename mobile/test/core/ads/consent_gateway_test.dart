/// O gateway do UMP (M4-T28, D-096): o que ele faz com o `ConsentInformation` do SDK. O formulário
/// em si só um aparelho prova (P-207); aqui o SDK é um falso e o canal de plataforma é simulado.
library;

import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:google_mobile_ads/google_mobile_ads.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/core/ads/consent.dart';
import 'package:limiar/core/ads/consent_gateway.dart';
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/profile_screen.dart';
import 'package:limiar/features/profile/wallet_store.dart';

import '../../support/ads_fakes.dart';
import '../../support/rewards_fakes.dart' show screenHarness;
import '../../support/shop_fakes.dart';

/// [ConsentInformation] falso: responde pelo roteiro e guarda os parâmetros recebidos.
class _FakeInfo implements ConsentInformation {
  bool updateSucceeds = true;
  bool neverAnswers = false;
  bool can = true;
  ConsentStatus status = ConsentStatus.obtained;
  PrivacyOptionsRequirementStatus options =
      PrivacyOptionsRequirementStatus.notRequired;
  bool throwOnRead = false;
  bool throwOnUpdate = false;

  /// Chamado quando a atualização chega ao SDK.
  void Function()? onUpdate;

  /// Se definido, o requisito só aparece depois de uma atualização bem-sucedida (como o SDK).
  PrivacyOptionsRequirementStatus? optionsAfterUpdate;
  final List<ConsentRequestParameters> params = <ConsentRequestParameters>[];

  @override
  void requestConsentInfoUpdate(
    ConsentRequestParameters p,
    OnConsentInfoUpdateSuccessListener success,
    OnConsentInfoUpdateFailureListener failure,
  ) {
    params.add(p);
    onUpdate?.call();
    if (throwOnUpdate) throw PlatformException(code: 'x');
    if (neverAnswers) return;
    if (updateSucceeds) {
      options = optionsAfterUpdate ?? options;
      success();
    } else {
      failure(FormError(errorCode: 3, message: 'sem rede'));
    }
  }

  @override
  Future<bool> canRequestAds() async {
    if (throwOnRead) throw PlatformException(code: 'x');
    return can;
  }

  @override
  Future<ConsentStatus> getConsentStatus() async => status;

  @override
  Future<PrivacyOptionsRequirementStatus>
  getPrivacyOptionsRequirementStatus() async {
    if (throwOnRead) throw PlatformException(code: 'x');
    return options;
  }

  @override
  Future<bool> isConsentFormAvailable() async => true;

  @override
  Future<void> reset() async {}
}

const String _umpChannel = 'plugins.flutter.io/google_mobile_ads/ump';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  late _FakeInfo info;
  late List<String> formCalls;

  setUp(() {
    info = _FakeInfo();
    formCalls = <String>[];
    // O canal do UMP (formulário): só registra a chamada e "fecha" o formulário sem erro.
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(
          const MethodChannel(_umpChannel, StandardMethodCodec()),
          (MethodCall call) async {
            formCalls.add(call.method);
            return null;
          },
        );
  });

  tearDown(() {
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
        .setMockMethodCallHandler(
          const MethodChannel(_umpChannel, StandardMethodCodec()),
          null,
        );
  });

  test(
    'SEC-R254-02: trava da idade durante a atualização: sem formulário',
    () async {
      var open = true;
      info.onUpdate = () => open = false;
      final g = UmpConsentGateway(
        flavor: Flavor.staging,
        information: info,
        isOpen: () => open,
      );
      expect((await g.gather()).canRequestAds, isFalse);
      expect(info.params, hasLength(1));
      expect(formCalls, isEmpty);
    },
  );

  UmpConsentGateway gateway({Flavor flavor = Flavor.staging}) =>
      UmpConsentGateway(
        flavor: flavor,
        information: info,
        updateTimeout: const Duration(milliseconds: 50),
      );

  test('atualiza as informações, abre o formulário se exigido e devolve o estado do SDK', () async {
    final state = await gateway().gather();
    expect(info.params, hasLength(1));
    expect(
      formCalls,
      contains('UserMessagingPlatform#loadAndShowConsentFormIfRequired'),
    );
    expect(
      state,
      const AdConsentState(
        canRequestAds: true,
        status: AdConsentStatus.obtained,
      ),
    );
    expect(state.personalized, isTrue);
  });

  test('mapeia cada status do UMP', () async {
    final cases = <ConsentStatus, AdConsentStatus>{
      ConsentStatus.obtained: AdConsentStatus.obtained,
      ConsentStatus.notRequired: AdConsentStatus.notRequired,
      ConsentStatus.required: AdConsentStatus.required,
      ConsentStatus.unknown: AdConsentStatus.unknown,
    };
    for (final e in cases.entries) {
      info.status = e.key;
      expect((await gateway().gather()).status, e.value, reason: e.key.name);
    }
  });

  test(
    'o jogador não respondeu: canRequestAds falso vira "sem pedido"',
    () async {
      info
        ..can = false
        ..status = ConsentStatus.required;
      final state = await gateway().gather();
      expect(state.canRequestAds, isFalse);
      expect(state.personalized, isFalse);
    },
  );

  test('falha de rede na atualização: não abre o formulário e vale o estado guardado', () async {
    info.updateSucceeds = false;
    final state = await gateway().gather();
    expect(formCalls, isEmpty);
    expect(state.canRequestAds, isTrue);
  });

  test('o SDK não responde à atualização: não prende o toque (vale o estado guardado)', () async {
    info.neverAnswers = true;
    final state = await gateway().gather();
    expect(formCalls, isEmpty);
    expect(state.canRequestAds, isTrue);
  });

  test('erro de plataforma ao ler o estado: falha fechada', () async {
    info.throwOnRead = true;
    expect(await gateway().gather(), AdConsentState.denied);
  });

  test('o app não é direcionado a menores (18+, termos): tagForUnderAgeOfConsent = false', () async {
    await gateway().gather();
    expect(info.params.single.tagForUnderAgeOfConsent, isFalse);
  });

  test('opções de privacidade: só "exigidas" quando o Google manda', () async {
    expect(await gateway().privacyOptionsRequired(), isFalse);
    info.options = PrivacyOptionsRequirementStatus.required;
    expect(await gateway().privacyOptionsRequired(), isTrue);
    info.options = PrivacyOptionsRequirementStatus.unknown;
    expect(await gateway().privacyOptionsRequired(), isFalse);
    info.throwOnRead = true;
    expect(await gateway().privacyOptionsRequired(), isFalse);
  });

  test('opções de privacidade: atualiza antes de ler e não mostra formulário (P-216)', () async {
    info
      ..options = PrivacyOptionsRequirementStatus.unknown
      ..optionsAfterUpdate = PrivacyOptionsRequirementStatus.required;
    expect(await gateway().privacyOptionsRequired(), isTrue);
    expect(info.params, hasLength(1));
    expect(info.params.single.tagForUnderAgeOfConsent, isFalse);
    expect(formCalls, isEmpty);
  });

  test('opções de privacidade: erro na atualização mantém o valor guardado (P-216)', () async {
    info
      ..options = PrivacyOptionsRequirementStatus.required
      ..updateSucceeds = false;
    expect(await gateway().privacyOptionsRequired(), isTrue);
    info
      ..updateSucceeds = true
      ..neverAnswers = true;
    expect(await gateway().privacyOptionsRequired(), isTrue);
    info
      ..neverAnswers = false
      ..throwOnUpdate = true;
    expect(await gateway().privacyOptionsRequired(), isTrue);
    expect(formCalls, isEmpty);
  });

  testWidgets(
    'Perfil aberto antes de qualquer vídeo: atualiza o UMP e mostra o botão (P-216)',
    (tester) async {
      // como numa sessão nova do SDK: o requisito só é conhecido depois da atualização
      info
        ..options = PrivacyOptionsRequirementStatus.unknown
        ..optionsAfterUpdate = PrivacyOptionsRequirementStatus.required;
      final equipped = EquippedStore();
      final wallet = WalletStore(api: ProfileApi(authedFor(FakeShopServer())));
      addTearDown(() {
        wallet.dispose();
        equipped.dispose();
      });
      await tester.pumpWidget(
        screenHarness(
          ProfileScreen(
            displayName: 'Jogador_1',
            equipped: equipped,
            wallet: wallet,
            rewarded: fakeRewarded(
              FakeAdsApi(),
              FakeAdGateway(),
              consent: gateway(),
            ),
          ),
        ),
      );
      await tester.pumpAndSettle();
      expect(info.params, hasLength(1));
      expect(find.text(kAdPrivacyLabel), findsOneWidget);
      expect(formCalls, isEmpty);
    },
  );

  test('showPrivacyOptions abre o formulário de opções e termina', () async {
    await gateway().showPrivacyOptions();
    expect(formCalls, contains('UserMessagingPlatform#showPrivacyOptionsForm'));
  });

  group('região forçada para teste (só dev e staging)', () {
    test(
      'em dev e staging, com região e aparelho, o UMP recebe a configuração',
      () async {
        for (final flavor in <Flavor>[Flavor.dev, Flavor.staging]) {
          info.params.clear();
          final cfg = umpDebugConfig(
            flavor: flavor,
            geography: 'EEA',
            device: ' ABC123 ',
          );
          expect(cfg, (
            geography: 'eea',
            device: 'ABC123',
          ), reason: flavor.name);
        }
      },
    );

    test('em prod é sempre ignorada, mesmo com os dois --dart-define', () {
      expect(
        umpDebugConfig(flavor: Flavor.prod, geography: 'eea', device: 'ABC'),
        isNull,
      );
    });

    test('sem região válida ou sem aparelho: nada é forçado', () {
      expect(
        umpDebugConfig(flavor: Flavor.dev, geography: '', device: 'ABC'),
        isNull,
      );
      expect(
        umpDebugConfig(flavor: Flavor.dev, geography: 'brasil', device: 'ABC'),
        isNull,
      );
      expect(
        umpDebugConfig(flavor: Flavor.dev, geography: 'eea', device: ''),
        isNull,
      );
    });
  });
}
