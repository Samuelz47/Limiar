/// Quem vende as fichas (`docs/02` §8.8, Decreto 7.962 art. 2º; P-569). Na tela vai só o nome: o
/// CPF e o endereço ficam na página publicada dos Termos (§5), preenchidos fora do git, e **não
/// entram no app** (D-265).
library;

/// O mesmo dos Termos (`docs/release/termos.md`); `--dart-define=SELLER_NAME=…` troca.
const String kSellerName = String.fromEnvironment(
  'SELLER_NAME',
  defaultValue: 'Samuel Gomes (Mast Studio)',
);
