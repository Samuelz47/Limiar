package tech.mastsoft.limiar

import org.junit.Assert.assertEquals
import org.junit.Test

/** MOB-08 (Android): a tabela do docs/05 §4.9.3. A mesma lista está em `RunnerTests.swift`. */
class AgeSignalRuleTest {
    private val table: List<Triple<Int?, Int?, String>> = listOf(
        // Google
        Triple(18, null, "adult"),
        Triple(16, 17, "minor"),
        Triple(null, null, "none"),
        Triple(15, null, "none"),
        // Apple
        Triple(null, 12, "minor"),
        Triple(13, 15, "minor"),
        Triple(null, 18, "minor"),
        // bordas
        Triple(19, null, "adult"),
        Triple(18, 18, "adult"),
        Triple(17, null, "none"),
        Triple(17, 18, "minor"),
        Triple(null, 19, "none"),
        Triple(16, 20, "none"),
    )

    @Test
    fun `MOB-08 cada par de limites vira adult, minor ou none`() {
        for ((lower, upper, expected) in table) {
            assertEquals("inferior $lower, superior $upper", expected, ageSignal(lower, upper))
        }
    }
}
