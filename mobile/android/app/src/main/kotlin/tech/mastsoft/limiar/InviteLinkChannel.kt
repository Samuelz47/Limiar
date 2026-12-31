package tech.mastsoft.limiar

import android.os.Handler
import android.os.Looper
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodCall
import io.flutter.plugin.common.MethodChannel

/**
 * Fila em memória de um único slot (vale o último link válido; consumo único).
 * Sem persistência em disco nem no Intent da MainActivity (SEC-S1-131, SEC-S1-141).
 */
internal class InviteLinkBuffer {
    private var pending: String? = null

    fun offer(raw: String?): Boolean {
        val accepted = InviteLinkRule.accept(raw) ?: return false
        pending = accepted
        return true
    }

    fun take(): String? {
        val link = pending
        pending = null
        return link
    }
}

/**
 * Canal `limiar/invite_links` (S1-T9b): entrega ao Dart apenas o último link válido recebido pela
 * [InviteLinkActivity], em memória. O código nunca vai para log.
 */
internal class InviteLinkChannel {
    private var channel: MethodChannel? = null

    fun register(messenger: BinaryMessenger) {
        channel = MethodChannel(messenger, NAME).also { it.setMethodCallHandler(::handle) }
        current = this
    }

    fun unregister() {
        channel?.setMethodCallHandler(null)
        channel = null
        if (current === this) current = null
    }

    private fun handle(call: MethodCall, result: MethodChannel.Result) {
        when (call.method) {
            "takeLink" -> result.success(buffer.take())
            else -> result.notImplemented()
        }
    }

    companion object {
        private const val NAME = "limiar/invite_links"

        /** Só na thread principal. */
        private val buffer = InviteLinkBuffer()
        private var current: InviteLinkChannel? = null

        fun offer(raw: String?): Boolean {
            if (!buffer.offer(raw)) return false
            Handler(Looper.getMainLooper()).post {
                current?.channel?.invokeMethod("received", null)
            }
            return true
        }
    }
}
