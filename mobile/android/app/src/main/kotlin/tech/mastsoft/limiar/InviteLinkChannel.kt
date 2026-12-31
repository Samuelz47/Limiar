package tech.mastsoft.limiar

import android.content.Intent
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodCall
import io.flutter.plugin.common.MethodChannel

/**
 * Canal `limiar/invite_links` (S1-T9b): recebe App Links na abertura e em `onNewIntent` e guarda
 * apenas o último link válido até o Dart buscá-lo com `takeLink`. O código nunca vai para log.
 */
internal class InviteLinkChannel {
    private var channel: MethodChannel? = null
    private var pending: String? = null
    private var lastIntent: Intent? = null

    fun register(messenger: BinaryMessenger) {
        channel = MethodChannel(messenger, NAME).also { it.setMethodCallHandler(::handle) }
    }

    fun unregister() {
        channel?.setMethodCallHandler(null)
        channel = null
    }

    fun onIntent(intent: Intent?) {
        if (intent == null || intent === lastIntent) return
        // Reaberto pela lista de recentes: é o link da abertura anterior.
        if (intent.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0) return
        if (intent.action != Intent.ACTION_VIEW) return
        val raw = try {
            intent.dataString
        } catch (_: RuntimeException) {
            null
        }
        val link = InviteLinkRule.accept(raw) ?: return
        lastIntent = intent
        pending = link
        channel?.invokeMethod("received", null)
    }

    private fun handle(call: MethodCall, result: MethodChannel.Result) {
        when (call.method) {
            "takeLink" -> {
                val link = pending
                pending = null
                result.success(link)
            }
            else -> result.notImplemented()
        }
    }

    companion object {
        private const val NAME = "limiar/invite_links"
    }
}
