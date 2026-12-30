/// Popup "Entrada em fichas" (`JOGAR` no lobby): valor da entrada dentro da faixa escolhida, por
/// passos de um ante, controle deslizante ou atalhos. Limites e ante vêm do servidor (`RoomConfig`),
/// que também valida o valor enviado.
library;

import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../../core/pixel/pixel_slider.dart';
import '../shop/chips_texts.dart' show fullChips;
import 'clareira.dart';
import 'rooms.dart';

abstract final class BuyInPickerKeys {
  static const Key panel = Key('buyin-picker');
  static const Key close = Key('buyin-close');
  static const Key value = Key('buyin-value');
  static const Key less = Key('buyin-less');
  static const Key more = Key('buyin-more');
}

class BuyInPicker extends StatelessWidget {
  const BuyInPicker({
    super.key = BuyInPickerKeys.panel,
    required this.room,
    required this.value,
    required this.onChanged,
    required this.onConfirm,
    required this.onClose,
    this.onClick,
  });

  final RoomConfig room;
  final int value;
  final ValueChanged<int> onChanged;
  final VoidCallback onConfirm;
  final VoidCallback onClose;

  /// `sfx_ui`, uma vez por toque em botão.
  final VoidCallback? onClick;

  static const List<String> _names = <String>['Mínima', 'Média', 'Máxima'];

  /// [raw] no passo de um ante mais próximo, sem sair da faixa.
  int _snap(int raw) {
    final step = math.max(1, room.ante);
    final steps = ((raw - room.minBuyIn) / step).round();
    return math.min(
      room.maxBuyIn,
      math.max(room.minBuyIn, room.minBuyIn + steps * step),
    );
  }

  VoidCallback _clicking(VoidCallback action) => () {
    onClick?.call();
    action();
  };

  VoidCallback? _step(int by) {
    final step = math.max(1, room.ante);
    final raw = value + by * step;
    final next = math.min(room.maxBuyIn, math.max(room.minBuyIn, raw));
    return next == value ? null : _clicking(() => onChanged(next));
  }

  @override
  Widget build(BuildContext context) {
    final presets = room.buyInPresets;
    final soft = LimiarText.body.copyWith(color: LimiarColors.text300);
    return ClareiraPopup(
      title: 'Entrada em fichas',
      closeKey: BuyInPickerKeys.close,
      closeOnVeil: true,
      onClose: _clicking(onClose),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: <Widget>[
          DigitText('Ante ${fullChips(room.ante)}', style: soft),
          const SizedBox(height: 4),
          Row(
            children: <Widget>[
              _StepButton(
                key: BuyInPickerKeys.less,
                sign: '−',
                label: 'Diminuir entrada',
                onTap: _step(-1),
              ),
              Expanded(
                child: Semantics(
                  liveRegion: true,
                  label: 'Entrada escolhida: ${fullChips(value)} fichas',
                  excludeSemantics: true,
                  child: FittedBox(
                    fit: BoxFit.scaleDown,
                    child: DigitText(
                      fullChips(value),
                      key: BuyInPickerKeys.value,
                      style: LimiarText.title.copyWith(
                        fontSize: 32,
                        color: LimiarColors.gold300,
                      ),
                    ),
                  ),
                ),
              ),
              _StepButton(
                key: BuyInPickerKeys.more,
                sign: '+',
                label: 'Aumentar entrada',
                onTap: _step(1),
              ),
            ],
          ),
          PixelSlider(
            min: room.minBuyIn,
            max: room.maxBuyIn,
            value: value,
            semanticLabel: 'Entrada em fichas',
            onChanged: (raw) {
              final v = _snap(raw);
              if (v != value) onChanged(v);
            },
          ),
          ExcludeSemantics(
            child: Row(
              mainAxisAlignment: MainAxisAlignment.spaceBetween,
              children: <Widget>[
                DigitText(fullChips(room.minBuyIn), style: soft),
                DigitText(fullChips(room.maxBuyIn), style: soft),
              ],
            ),
          ),
          const SizedBox(height: 8),
          Row(
            children: <Widget>[
              for (var i = 0; i < presets.length; i++) ...<Widget>[
                if (i > 0) const SizedBox(width: 6),
                Expanded(
                  child: _Preset(
                    name: _names[i],
                    amount: presets[i],
                    selected: presets[i] == value,
                    onTap: _clicking(() => onChanged(presets[i])),
                  ),
                ),
              ],
            ],
          ),
          const SizedBox(height: 14),
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: ClareiraButton(label: 'Entrar', onTap: _clicking(onConfirm)),
          ),
          const SizedBox(height: 4),
        ],
      ),
    );
  }
}

class _StepButton extends StatelessWidget {
  const _StepButton({
    super.key,
    required this.sign,
    required this.label,
    required this.onTap,
  });

  final String sign;
  final String label;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) => ClareiraTap(
    label: label,
    onTap: onTap,
    child: Container(
      width: kMinTouchTargetDp,
      height: kMinTouchTargetDp,
      alignment: Alignment.center,
      decoration: BoxDecoration(
        color: LimiarColors.felt900,
        border: Border.all(color: LimiarColors.jade400, width: 2),
      ),
      child: Text(
        sign,
        textScaler: TextScaler.noScaling,
        style: LimiarText.title,
      ),
    ),
  );
}

class _Preset extends StatelessWidget {
  const _Preset({
    required this.name,
    required this.amount,
    required this.selected,
    required this.onTap,
  });

  final String name;
  final int amount;
  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) => ClareiraTap(
    label: '$name, ${fullChips(amount)} fichas',
    selected: selected,
    onTap: onTap,
    child: Container(
      constraints: const BoxConstraints(minHeight: kMinTouchTargetDp),
      padding: const EdgeInsets.symmetric(vertical: 6, horizontal: 4),
      decoration: BoxDecoration(
        color: selected ? LimiarColors.jade700 : LimiarColors.felt800,
        border: Border.all(
          color: selected ? LimiarColors.gold300 : LimiarColors.felt500,
          width: 2,
        ),
      ),
      child: FittedBox(
        fit: BoxFit.scaleDown,
        child: Column(
          children: <Widget>[
            Text(name, style: LimiarText.body.copyWith(fontSize: 18)),
            DigitText(
              fullChips(amount),
              style: LimiarText.body.copyWith(color: LimiarColors.gold300),
            ),
          ],
        ),
      ),
    ),
  );
}
