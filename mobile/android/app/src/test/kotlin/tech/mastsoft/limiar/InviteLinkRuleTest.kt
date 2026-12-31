package tech.mastsoft.limiar

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/** S1-T9b: filtro nativo de App Links no Android. */
class InviteLinkRuleTest {
    private val code = "K7Q2M9XR4T"

    @Test
    fun `aceita amigo e sala com e sem barra antes do fragmento`() {
        for (link in listOf(
            "https://limiar.mastsoft.tech/amigo#$code",
            "https://limiar.mastsoft.tech/amigo/#$code",
            "https://limiar.mastsoft.tech/sala#$code",
            "https://limiar.mastsoft.tech/sala/#$code",
        )) {
            assertEquals(link, InviteLinkRule.accept(link))
        }
    }

    @Test
    fun `rejeita links hostis, malformados, outro host ou esquema próprio`() {
        for (bad in listOf(
            null,
            "",
            "limiar://amigo#$code",
            "limiar://sala#$code",
            "http://limiar.mastsoft.tech/amigo#$code",
            "https://outro.example/amigo#$code",
            "https://limiar.mastsoft.tech.evil.test/amigo#$code",
            "https://other@limiar.mastsoft.tech/amigo#$code",
            "https://limiar.mastsoft.tech:443/amigo#$code",
            "https://limiar.mastsoft.tech/amigo?x=1#$code",
            "https://limiar.mastsoft.tech/amigo/?#$code",
            "https://limiar.mastsoft.tech/amigo//#$code",
            "https://limiar.mastsoft.tech/amigo/extra#$code",
            "https://limiar.mastsoft.tech/amigos#$code",
            "https://limiar.mastsoft.tech/termos#$code",
            "https://limiar.mastsoft.tech/amigo",
            "https://limiar.mastsoft.tech/amigo#",
            "https://limiar.mastsoft.tech/sala/",
            "https://limiar.mastsoft.tech/%61migo#$code",
            "https://limiar.mastsoft.tech/amigo#${code.lowercase()}",
            "https://limiar.mastsoft.tech/amigo#I7Q2M9XR4T",
            "https://limiar.mastsoft.tech/amigo#K7Q2M9XR4U",
            "https://limiar.mastsoft.tech/amigo#${code}A",
            "https://limiar.mastsoft.tech/amigo#$code\n",
            " https://limiar.mastsoft.tech/amigo#$code",
        )) {
            assertNull(bad, InviteLinkRule.accept(bad))
        }
    }
}
