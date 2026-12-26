/// Quem vende as fichas (`docs/02` §8.8, Decreto 7.962 art. 2º; P-569). O CPF e o endereço **não
/// vão para o repositório**: entram no build por `--dart-define=SELLER_DOCUMENT=…` e
/// `SELLER_ADDRESS=…`.
library;

import '../../app/flavor.dart';

class SellerInfo {
  const SellerInfo({
    this.name = kSellerName,
    this.document = '',
    this.address = '',
  });

  /// Os valores do build.
  static const SellerInfo current = SellerInfo(
    name: String.fromEnvironment('SELLER_NAME', defaultValue: kSellerName),
    document: String.fromEnvironment('SELLER_DOCUMENT'),
    address: String.fromEnvironment('SELLER_ADDRESS'),
  );

  final String name;
  final String document;
  final String address;

  bool get complete =>
      name.trim().isNotEmpty &&
      document.trim().isNotEmpty &&
      address.trim().isNotEmpty;

  /// Em `prod`, sem os dados do vendedor, nada se vende.
  bool allowsSale(Flavor flavor) => flavor != Flavor.prod || complete;
}

/// O mesmo dos Termos (`docs/release/termos.md`).
const String kSellerName = 'Samuel Gomes (Mast Studio)';
