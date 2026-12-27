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

}
