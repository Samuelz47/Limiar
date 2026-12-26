import 'package:fake_async/fake_async.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/features/table/fx/animation_queue.dart';
import 'package:limiar/features/table/fx/juice_cues.dart';

/// `docs/05` §5.3: a fila roda as batidas em ordem por cima do estado; com mais de 1,5 s de atraso
/// faz fast-forward; o snapshot limpa.
void main() {
  JuiceBeat beat(int ms, {String label = '', bool immediate = false}) =>
      JuiceBeat(
        const <JuiceCue>[SfxCue(Sfx.chip)],
        occupancy: Duration(milliseconds: ms),
        immediate: immediate,
        label: label,
      );

  ({AnimationQueue q, List<String> started, List<QueueFlush> flushes}) make(
    FakeAsync async,
  ) {
    final started = <String>[];
    final flushes = <QueueFlush>[];
    final q = AnimationQueue(
      onBeat: (b) => started.add(b.label),
      onFlush: flushes.add,
      elapsed: () => async.elapsed,
    );
    return (q: q, started: started, flushes: flushes);
  }

  test(
    'as batidas começam em ordem, cada uma depois da ocupação da anterior',
    () {
      fakeAsync((async) {
        final (:q, :started, :flushes) = make(async);
        q
          ..add(beat(300, label: 'a'))
          ..add(beat(200, label: 'b'))
          ..add(beat(100, label: 'c'));
        expect(started, <String>['a']);
        async.elapse(const Duration(milliseconds: 299));
        expect(started, <String>['a']);
        async.elapse(const Duration(milliseconds: 1));
        expect(started, <String>['a', 'b']);
        async.elapse(const Duration(milliseconds: 200));
        expect(started, <String>['a', 'b', 'c']);
        async.elapse(const Duration(seconds: 1));
        expect(q.pendingCount, 0);
        expect(q.backlog, Duration.zero);
        expect(flushes, isEmpty);
      });
    },
  );

  test('batida imediata (seu turno) fura a fila', () {
    fakeAsync((async) {
      final (:q, :started, flushes: _) = make(async);
      q
        ..add(beat(600, label: 'a'))
        ..add(beat(600, label: 'b'))
        ..add(beat(0, label: 'turno', immediate: true));
      expect(started, <String>['a', 'turno']);
    });
  });

  test('atraso até 1,5 s: tudo toca, sem fast-forward', () {
    fakeAsync((async) {
      final (:q, :started, :flushes) = make(async);
      for (var i = 0; i < 6; i++) {
        q.add(
          beat(300, label: '$i'),
        ); // a 6ª começaria com 1,5 s de atraso: ainda vale
      }
      async.elapse(const Duration(seconds: 3));
      expect(started, hasLength(6));
      expect(flushes, isEmpty);
      expect(q.fastForwards, 0);
    });
  });

  test('atraso > 1,5 s: fast-forward termina tudo na hora', () {
    fakeAsync((async) {
      final (:q, :started, :flushes) = make(async);
      for (var i = 0; i < 7; i++) {
        q.add(beat(300, label: '$i'));
      }
      // a 7ª começaria com 1,8 s de atraso
      expect(q.fastForwards, 1);
      expect(flushes, <QueueFlush>[QueueFlush.fastForward]);
      expect(q.pendingCount, 0);
      expect(q.backlog, Duration.zero);
      // o que estava pendente não toca depois
      async.elapse(const Duration(seconds: 5));
      expect(started, <String>['0']);
      // e a fila volta a funcionar
      q.add(beat(100, label: 'depois'));
      expect(started.last, 'depois');
    });
  });

  test('o atraso conta o tempo que já passou da batida atual', () {
    fakeAsync((async) {
      final (:q, started: _, :flushes) = make(async);
      q.add(beat(1000, label: 'longa'));
      async.elapse(const Duration(milliseconds: 900));
      expect(q.backlog, const Duration(milliseconds: 100));
      q
        ..add(beat(700))
        ..add(beat(700)); // começa com 0,8 s de atraso
      expect(flushes, isEmpty);
      q.add(beat(100)); // começaria com 1,5 s: ainda vale
      expect(flushes, isEmpty);
      q.add(beat(100)); // 1,6 s
      expect(flushes, <QueueFlush>[QueueFlush.fastForward]);
    });
  });

  test('clear (TableSnapshot/Resync) esvazia sem contar como fast-forward', () {
    fakeAsync((async) {
      final (:q, :started, :flushes) = make(async);
      q
        ..add(beat(300, label: 'a'))
        ..add(beat(300, label: 'b'))
        ..clear();
      expect(flushes, <QueueFlush>[QueueFlush.reset]);
      expect(q.fastForwards, 0);
      async.elapse(const Duration(seconds: 1));
      expect(started, <String>['a']);
    });
  });
}
