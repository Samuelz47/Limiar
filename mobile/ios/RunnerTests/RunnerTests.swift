import Testing

@testable import Runner

struct RunnerTests {

  /// MOB-08 (iOS): a tabela do docs/05 §4.9.3. A mesma lista está em `AgeSignalRuleTest.kt`.
  /// Roda no `ci-ios`, no simulador; a saída para o docs/04 A6 é o log dessa execução.
  @Test func ageSignalTable() {
    let table: [(lower: Int?, upper: Int?, expected: String)] = [
      // Google
      (18, nil, "adult"),
      (16, 17, "minor"),
      (nil, nil, "none"),
      (15, nil, "none"),
      // Apple
      (nil, 12, "minor"),
      (13, 15, "minor"),
      (nil, 18, "minor"),
      // bordas
      (19, nil, "adult"),
      (18, 18, "adult"),
      (17, nil, "none"),
      (17, 18, "minor"),
      (nil, 19, "none"),
      (16, 20, "none"),
    ]
    for row in table {
      #expect(
        ageSignal(lower: row.lower, upper: row.upper) == row.expected,
        "inferior \(String(describing: row.lower)), superior \(String(describing: row.upper))"
      )
    }
  }

  /// S1-T9b (iOS): filtro nativo de Universal Links.
  @Test func inviteLinkRule() {
    let code = "K7Q2M9XR4T"
    for valid in [
      "https://limiar.mastsoft.tech/amigo#\(code)",
      "https://limiar.mastsoft.tech/amigo/#\(code)",
      "https://limiar.mastsoft.tech/sala#\(code)",
      "https://limiar.mastsoft.tech/sala/#\(code)",
    ] {
      #expect(acceptInviteLink(valid) == valid, "devia aceitar \(valid)")
    }
    for invalid: String? in [
      nil,
      "",
      "limiar://amigo#\(code)",
      "limiar://sala#\(code)",
      "http://limiar.mastsoft.tech/amigo#\(code)",
      "https://outro.example/amigo#\(code)",
      "https://limiar.mastsoft.tech.evil.test/amigo#\(code)",
      "https://other@limiar.mastsoft.tech/amigo#\(code)",
      "https://limiar.mastsoft.tech:443/amigo#\(code)",
      "https://limiar.mastsoft.tech/amigo?x=1#\(code)",
      "https://limiar.mastsoft.tech/amigo/?#\(code)",
      "https://limiar.mastsoft.tech/amigo//#\(code)",
      "https://limiar.mastsoft.tech/amigo/extra#\(code)",
      "https://limiar.mastsoft.tech/termos#\(code)",
      "https://limiar.mastsoft.tech/amigo",
      "https://limiar.mastsoft.tech/amigo#",
      "https://limiar.mastsoft.tech/sala/",
      "https://limiar.mastsoft.tech/%61migo#\(code)",
      "https://limiar.mastsoft.tech/amigo#\(code.lowercased())",
      "https://limiar.mastsoft.tech/amigo#I7Q2M9XR4T",
      "https://limiar.mastsoft.tech/amigo#K7Q2M9XR4U",
      "https://limiar.mastsoft.tech/amigo#\(code)A",
      "https://limiar.mastsoft.tech/amigo#\(code)\n",
      " https://limiar.mastsoft.tech/amigo#\(code)",
    ] {
      #expect(acceptInviteLink(invalid) == nil, "devia rejeitar \(String(describing: invalid))")
    }
  }

}
