/// Licenças das fontes empacotadas (SIL OFL 1.1) no `LicenseRegistry` (P-65). As das
/// dependências entram sozinhas: o Flutter registra o `LICENSE` de cada pacote no build.
library;

import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart' show rootBundle;

/// Família como aparece na tela → texto da licença no bundle (`pubspec.yaml`).
const Map<String, String> kFontLicenses = <String, String>{
  'Pixelify Sans': 'assets/fonts/OFL-PixelifySans.txt',
  'Silkscreen': 'assets/fonts/OFL-Silkscreen.txt',
};

bool _registered = false;

/// Chamar uma vez, no `main`. Repetir não duplica.
void registerFontLicenses() {
  if (_registered) return;
  _registered = true;
  LicenseRegistry.addLicense(fontLicenses);
}

Stream<LicenseEntry> fontLicenses() async* {
  for (final font in kFontLicenses.entries) {
    yield LicenseEntryWithLineBreaks(
      <String>[font.key],
      await rootBundle.loadString(font.value),
    );
  }
}
