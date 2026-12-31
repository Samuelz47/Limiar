package tech.mastsoft.limiar

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** S1-T9b: filtro nativo e fila em memória de App Links no Android. */
class InviteLinkRuleTest {
    private val code = "K7Q2M9XR4T"
    private val other = "B8R3N0YS5V"

    @Test
    fun `buffer guarda último link válido, ignora hostil e consome uma única vez`() {
        var now = 1_000L
        val buffer = InviteLinkBuffer { now }
        val first = "https://limiar.mastsoft.tech/amigo#$code"
        val second = "https://limiar.mastsoft.tech/sala/#$other"

        assertTrue(buffer.offer(first))
        assertFalse(buffer.offer("https://evil.example/amigo#$other"))
        assertEquals(first, buffer.take())
        assertNull(buffer.take())

        assertTrue(buffer.offer(first))
        assertTrue(buffer.offer(second))
        assertEquals(second, buffer.take())
        assertNull(buffer.take())
    }

    @Test
    fun `SEC-S1-143: buffer nativo vence em 10 min e rejeita diferença negativa de relógio`() {
        var now = 5_000L
        val buffer = InviteLinkBuffer { now }
        val link = "https://limiar.mastsoft.tech/amigo#$code"

        assertTrue(buffer.offer(link))
        now += InviteLinkBuffer.TTL_MS - 1L
        assertEquals(link, buffer.take())

        assertTrue(buffer.offer(link))
        now += InviteLinkBuffer.TTL_MS
        assertNull(buffer.take())

        assertTrue(buffer.offer(link))
        now -= 1L
        assertNull(buffer.take())
    }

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
