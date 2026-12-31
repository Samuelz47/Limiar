package tech.mastsoft.limiar

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/** PUSH-06, parte nativa. */
class PushTapRuleTest {
    private val fcm = mapOf<String, Any?>(
        "google.message_id" to "0:1", "google.ttl" to 600, "gcm.n.analytics_data" to Any(),
        "from" to "1", "collapse_key" to "k",
        "PROXY_PACKAGE" to "io.flutter.plugins.inapppurchase",
    )

    @Test
    fun `só os dados do servidor passam`() {
        val data = mapOf("type" to "invite", "inviteId" to "id")
        assertEquals(data, PushTapRule.payload(fcm + data))
    }

    @Test
    fun `campo a mais ou de outro tipo chega ao Dart para ser recusado`() {
        assertEquals(
            mapOf("type" to "invite", "inviteId" to null, "x" to "1"),
            PushTapRule.payload(fcm + mapOf("type" to "invite", "inviteId" to 7, "x" to "1")),
        )
    }

    @Test
    fun `abertura comum não é toque`() {
        assertNull(PushTapRule.payload(emptyMap()))
        assertNull(PushTapRule.payload(mapOf("type" to "invite", "inviteId" to "id")))
    }
}
