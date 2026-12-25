/// Regra dos limites de idade (docs/05 §4.9.3): `adult`, `minor` ou `none`. É a mesma do
/// `AgeSignalRule.kt`. Tabela testada em `RunnerTests` (MOB-08).
func ageSignal(lower: Int?, upper: Int?) -> String {
  if let lower, lower >= 18 { return "adult" }
  // 18 também é menor: na Apple, com um corte só, o superior é o próprio corte, não a idade máxima
  if let upper, upper <= 18 { return "minor" }
  return "none"
}
