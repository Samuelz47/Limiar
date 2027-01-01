import Foundation

/// Filtro estrito na entrada do iOS Universal Link (S1-T9b, docs/03 §3.10.3 e §3.11.2).
/// Aceita só /amigo e /sala (com e sem barra antes do #) do domínio do site com código canônico de
/// 10 caracteres Crockford. O Dart ainda passa o texto pelos leitores de convite. Nada vai para log.
func acceptInviteLink(_ raw: String?) -> String? {
  guard let raw else { return nil }
  let prefixes = [
    "https://limiar.mastsoft.tech/amigo#",
    "https://limiar.mastsoft.tech/amigo/#",
    "https://limiar.mastsoft.tech/sala#",
    "https://limiar.mastsoft.tech/sala/#",
  ]
  for prefix in prefixes {
    guard raw.hasPrefix(prefix) else { continue }
    let suffix = raw.dropFirst(prefix.count)
    let bytes = suffix.utf8
    guard bytes.count == 10, bytes.allSatisfy(isCanonicalCrockfordByte) else {
      return nil
    }
    return raw
  }
  return nil
}

private func isCanonicalCrockfordByte(_ byte: UInt8) -> Bool {
  switch byte {
  case 0x30...0x39,  // 0-9
    0x41...0x48,     // A-H
    0x4A, 0x4B,      // J, K
    0x4D, 0x4E,      // M, N
    0x50...0x54,     // P-T
    0x56...0x5A:     // V-Z
    return true
  default:
    return false
  }
}
