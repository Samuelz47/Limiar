package tech.mastsoft.limiar

import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodCall
import io.flutter.plugin.common.MethodChannel

/**
 * Fila em memória de um único slot com prazo monotônico de 10 min (vale o último link válido;
 * consumo único; diferença negativa também conta como vencida — SEC-S1-131, SEC-S1-141, SEC-S1-143).
 */
internal class InviteLinkBuffer(
    private val nowMs: () -> Long = { SystemClock.elapsedRealtime() },
) {
    private var pending: String? = null
    private var offeredAtMs: Long = 0L

    fun offer(raw: String?): Boolean {
        val accepted = InviteLinkRule.accept(raw) ?: return false
        pending = accepted
        offeredAtMs = nowMs()
        return true
    }

    fun take(): String? {
        val link = pending ?: return null
        val elapsed = nowMs() - offeredAtMs
        pending = null
        offeredAtMs = 0L
        if (elapsed < 0L || elapsed >= TTL_MS) return null
        return link
    }

    companion object {
        const val TTL_MS = 10L * 60L * 1000L
    }
}

/**
 * Canal `limiar/invite_links` (S1-T9b): entrega ao Dart apenas o último link válido recebido pela
 * [InviteLinkActivity], em memória e dentro do prazo. O código nunca vai para log.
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

        /** Só na thread principal. Usa relógio monotônico imune ao ajuste de hora (SEC-S1-143). */
        private val buffer = InviteLinkBuffer { SystemClock.elapsedRealtime() }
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
