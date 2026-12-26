package tech.mastsoft.limiar

/**
 * Regra dos limites de idade (docs/05 §4.9.3): `adult`, `minor` ou `none`. É a mesma do
 * `AgeSignalRule.swift`. Tabela testada em `AgeSignalRuleTest` (MOB-08).
 */
internal fun ageSignal(lower: Int?, upper: Int?): String = when {
    lower != null && lower >= 18 -> "adult"
    // 18 também é menor: na Apple, com um corte só, o superior é o próprio corte, não a idade máxima
    upper != null && upper <= 18 -> "minor"
    else -> "none"
}
