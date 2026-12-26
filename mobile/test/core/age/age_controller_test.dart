import 'package:fake_async/fake_async.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_signal.dart';

import '../../support/age_fakes.dart';

void main() {
  late FakeAgeSource source;
  late AgeController age;
  late List<String> log;

  setUp(() {
    source = FakeAgeSource();
    log = <String>[];
    age = AgeController(
      source: source,
      onEnter: () => log.add('enter'),
      onBlock: () => log.add('block'),
    );
  });

  void run(void Function(FakeAsync async) body) => fakeAsync((async) {
    body(async);
    age.dispose();
  });

  group('MOB-10: a espera da abertura', () {
    test('adult entra e libera a compra; none entra sem ela', () {
      for (final signal in <AgeSignal>[AgeSignal.adult, AgeSignal.none]) {
        source = FakeAgeSource();
        final age = AgeController(source: source);
        fakeAsync((async) {
          age.start();
          expect(age.entered, isFalse);
          source.answer(signal);
          async.flushMicrotasks();
          expect(age.entered, isTrue);
          expect(age.purchaseCleared, signal == AgeSignal.adult);
          expect(async.pendingTimers, isEmpty);
        });
      }
    });

    test('fundo, texto em 1 s, botão só em 10 s, entra sozinho em 2 min', () {
      run((async) {
        age.start();
        expect(age.wait, AgeWait.silent);
        async.elapse(const Duration(milliseconds: 999));
        expect(age.wait, AgeWait.silent);
        async.elapse(const Duration(milliseconds: 1));
        expect(age.wait, AgeWait.message);
        age.skipWait();
        async.elapse(const Duration(milliseconds: 8999));
        expect(age.wait, AgeWait.message);
        expect(age.entered, isFalse);
        async.elapse(const Duration(milliseconds: 1));
        expect(age.wait, AgeWait.skippable);
        async.elapse(const Duration(seconds: 109, milliseconds: 999));
        expect(age.entered, isFalse);
        async.elapse(const Duration(milliseconds: 1));
        expect(age.entered, isTrue);
        expect(age.purchaseCleared, isFalse);
        expect(log, <String>['enter']);
      });
    });

    test('o start repetido não faz outro pedido', () {
      run((async) {
        age
          ..start()
          ..start();
        expect(source.requests, hasLength(1));
      });
    });
  });

  group('MOB-11: resposta atrasada', () {
    void enterWithoutSignal(FakeAsync async) {
      age.start();
      async.elapse(const Duration(seconds: 10));
      age.skipWait();
      expect(age.entered, isTrue);
    }

    test('adult atrasado só libera a compra', () {
      run((async) {
        enterWithoutSignal(async);
        source.answer(AgeSignal.adult);
        async.flushMicrotasks();
        expect(age.purchaseCleared, isTrue);
        expect(log, <String>['enter']);
      });
    });

    test('minor atrasado bloqueia; none não desfaz, adult desfaz', () {
      run((async) {
        enterWithoutSignal(async);
        source.answer(AgeSignal.minor);
        async.flushMicrotasks();
        expect(age.stage, AgeStage.blocked);
        expect(age.purchaseCleared, isFalse);
        expect(log, <String>['enter', 'block']);

        age.recheck();
        source.answer(AgeSignal.none);
        async.flushMicrotasks();
        expect(age.stage, AgeStage.blocked);
        expect(age.wait, isNull);

        age.recheck();
        source.answer(AgeSignal.adult);
        async.flushMicrotasks();
        expect(age.entered, isTrue);
        expect(age.purchaseCleared, isTrue);
        expect(log, <String>['enter', 'block', 'enter']);
      });
    });

    test('minor na abertura: nunca entra, nem com VOLTAR nem em 2 min', () {
      run((async) {
        age.start();
        source.answer(AgeSignal.minor);
        async.flushMicrotasks();
        expect(age.stage, AgeStage.blocked);

        age.recheck();
        async.elapse(const Duration(seconds: 10));
        age.skipWait();
        expect(age.stage, AgeStage.blocked);
        expect(age.wait, isNull);

        age.recheck(); // o mesmo pedido ainda está em voo
        expect(source.requests, hasLength(2));
        async.elapse(const Duration(minutes: 3));
        expect(age.stage, AgeStage.blocked);
        expect(age.wait, isNull);
        expect(log, isEmpty);
      });
    });

    test('um pedido por vez; depois de 2 min, um toque abre outro', () {
      run((async) {
        enterWithoutSignal(async);
        bool? result;
        age.recheckForPurchase().then((v) => result = v);
        age.recheckForPurchase().ignore();
        async.flushMicrotasks();
        expect(source.requests, hasLength(1));
        async.elapse(const Duration(minutes: 2));
        expect(result, isFalse);

        age.recheckForPurchase().then((v) => result = v);
        async.flushMicrotasks();
        expect(source.requests, hasLength(2));
        source.answer(AgeSignal.adult);
        async.flushMicrotasks();
        expect(result, isTrue);

        age.recheckForPurchase().ignore(); // já liberada: não pergunta de novo
        async.flushMicrotasks();
        expect(source.requests, hasLength(2));
      });
    });

    test('dois pedidos: o adult velho não desfaz o minor novo', () {
      run((async) {
        enterWithoutSignal(async);
        async.elapse(const Duration(minutes: 2));
        age.recheckForPurchase().ignore();
        async.flushMicrotasks();
        source.answer(AgeSignal.minor, 1);
        async.flushMicrotasks();
        expect(age.stage, AgeStage.blocked);
        source.answer(AgeSignal.adult, 0);
        async.flushMicrotasks();
        expect(age.stage, AgeStage.blocked);
      });
    });

    test('dois pedidos: o adult velho não vale; o minor velho ainda vale', () {
      for (final old in <AgeSignal>[AgeSignal.adult, AgeSignal.minor]) {
        source = FakeAgeSource();
        final age = AgeController(source: source);
        fakeAsync((async) {
          age.start();
          async.elapse(const Duration(minutes: 2));
          bool? result;
          age.recheckForPurchase().then((v) => result = v);
          async.flushMicrotasks();
          source.answer(old, 0);
          async.flushMicrotasks();
          expect(age.purchaseCleared, isFalse);
          expect(age.entered, old == AgeSignal.adult);
          expect(result, isNull);
          source.answer(AgeSignal.none, 1);
          async.flushMicrotasks();
          expect(result, isFalse);
          expect(age.entered, old == AgeSignal.adult);
          age.dispose();
        });
      }
    });

    test(
      'minor no pedido da compra bloqueia o app; bloqueado, não pergunta',
      () {
        run((async) {
          age.start();
          source.answer(AgeSignal.none);
          async.flushMicrotasks();
          bool? result;
          age.recheckForPurchase().then((v) => result = v);
          async.flushMicrotasks();
          source.answer(AgeSignal.minor);
          async.flushMicrotasks();
          expect(result, isFalse);
          expect(log, <String>['enter', 'block']);
          age.recheckForPurchase().ignore();
          async.flushMicrotasks();
          expect(source.requests, hasLength(2));
        });
      },
    );
  });

  group('a ponte', () {
    TestWidgetsFlutterBinding.ensureInitialized();
    const channel = MethodChannel(kAgeSignalChannelName);
    final messenger =
        TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    tearDown(() => messenger.setMockMethodCallHandler(channel, null));

    test(
      'MOB-10: ausente, com erro ou com valor estranho é sem sinal',
      () async {
        const store = ChannelAgeSignalSource();
        expect(await store.check(), AgeSignal.none); // canal ausente
        messenger.setMockMethodCallHandler(
          channel,
          (_) async => throw PlatformException(code: 'x'),
        );
        expect(await store.check(), AgeSignal.none);
        for (final raw in <Object?>[null, 'ADULT', '18', 18, true]) {
          messenger.setMockMethodCallHandler(channel, (_) async => raw);
          expect(await store.check(), AgeSignal.none, reason: '$raw');
        }
      },
    );

    test('adult, minor e none chegam pelo método check', () async {
      for (final signal in AgeSignal.values) {
        messenger.setMockMethodCallHandler(channel, (call) async {
          expect(call.method, 'check');
          expect(call.arguments, isNull);
          return signal.name;
        });
        expect(await const ChannelAgeSignalSource().check(), signal);
      }
    });
  });

  test('MOB-12: AGE_SIGNAL_FAKE é ignorado em prod', () {
    for (final raw in <String>['adult', 'minor', 'none', 'x']) {
      expect(Flavor.prod.ageSignalFakeFrom(raw), isNull);
    }
    expect(Flavor.dev.ageSignalFakeFrom('adult'), 'adult');
    expect(Flavor.staging.ageSignalFakeFrom('minor'), 'minor');
    expect(Flavor.staging.ageSignalFakeFrom(''), isNull);
    expect(
      () => Flavor.staging.ageSignalFakeFrom('Adult'),
      throwsArgumentError,
    );
  });
}
