/// Tela de Licenças (`docs/05` §4.2, P-65): as fontes OFL e as dependências, lidas do
/// `LicenseRegistry`. Aberta pelo Perfil.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/licenses.dart';
import '../../app/theme/theme.dart';
import '../lobby/lobby_screen.dart' show LobbyButton;

const String kLicensesError = 'Não foi possível carregar as licenças.';

class LicensesScreen extends StatefulWidget {
  const LicensesScreen({super.key, this.onBack});

  final VoidCallback? onBack;

  @override
  State<LicensesScreen> createState() => _LicensesScreenState();
}

class _LicensesScreenState extends State<LicensesScreen> {
  /// Pacote → licenças; `null` enquanto carrega.
  Map<String, List<LicenseEntry>>? _licenses;
  bool _failed = false;

  /// Pacote com o texto aberto; `null` mostra a lista.
  String? _open;

  @override
  void initState() {
    super.initState();
    unawaited(_load());
  }

  Future<void> _load() async {
    final byPackage = <String, List<LicenseEntry>>{};
    try {
      await for (final entry in LicenseRegistry.licenses) {
        for (final package in entry.packages) {
          (byPackage[package] ??= <LicenseEntry>[]).add(entry);
        }
      }
    } on Object catch (e) {
      debugPrint('LicensesScreen: $e');
      if (mounted) setState(() => _failed = true);
      return;
    }
    if (mounted) setState(() => _licenses = byPackage);
  }

  void _back() {
    if (_open != null) {
      setState(() => _open = null);
    } else {
      widget.onBack?.call();
    }
  }

  @override
  Widget build(BuildContext context) {
    final open = _open;
    return PopScope(
      canPop: false,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop) _back();
      },
      child: ColoredBox(
        color: LimiarColors.felt900,
        child: SafeArea(
          child: ContentWidth(
            child: Padding(
              padding: const EdgeInsets.all(16),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: <Widget>[
                  Row(
                    children: <Widget>[
                      LobbyButton(label: 'VOLTAR', onTap: _back),
                      const SizedBox(width: 12),
                      Expanded(
                        child: Text(
                          open ?? 'Licenças',
                          style: LimiarText.title,
                        ),
                      ),
                    ],
                  ),
                  const SizedBox(height: 16),
                  Expanded(child: open == null ? _list() : _text(open)),
                ],
              ),
            ),
          ),
        ),
      ),
    );
  }

  Widget _list() {
    final licenses = _licenses;
    if (licenses == null) {
      return Center(
        child: Text(
          _failed ? kLicensesError : 'Carregando...',
          textAlign: TextAlign.center,
          style: LimiarText.body,
        ),
      );
    }
    final fonts = kFontLicenses.keys.where(licenses.containsKey).toList();
    final packages =
        licenses.keys.where((p) => !kFontLicenses.containsKey(p)).toList()
          ..sort();
    final rows = <(bool header, String label)>[
      if (fonts.isNotEmpty) (true, 'Fontes (SIL OFL 1.1)'),
      for (final f in fonts) (false, f),
      if (packages.isNotEmpty) (true, 'Bibliotecas'),
      for (final p in packages) (false, p),
    ];
    return ListView.builder(
      key: const Key('licenses-list'),
      itemCount: rows.length,
      itemBuilder: (context, i) {
        final (header, label) = rows[i];
        return Padding(
          padding: const EdgeInsets.only(bottom: 8),
          child: header
              ? Text(label, style: LimiarText.label)
              : LobbyButton(
                  key: Key('license-$label'),
                  label: label,
                  onTap: () => setState(() => _open = label),
                ),
        );
      },
    );
  }

  Widget _text(String package) {
    final paragraphs = <LicenseParagraph>[
      for (final entry in _licenses![package]!) ...entry.paragraphs,
    ];
    return ListView.builder(
      key: Key('license-text-$package'),
      itemCount: paragraphs.length,
      itemBuilder: (context, i) {
        final p = paragraphs[i];
        final centered = p.indent == LicenseParagraph.centeredIndent;
        return Padding(
          padding: EdgeInsets.only(
            left: centered ? 0 : 16.0 * p.indent,
            bottom: 8,
          ),
          child: Text(
            p.text,
            textAlign: centered ? TextAlign.center : TextAlign.start,
            style: LimiarText.caption,
          ),
        );
      },
    );
  }
}
