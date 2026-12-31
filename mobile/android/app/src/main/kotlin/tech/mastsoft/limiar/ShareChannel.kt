package tech.mastsoft.limiar

import android.app.Activity
import android.content.ActivityNotFoundException
import android.content.Intent
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodChannel

/** Abre a folha de compartilhar do sistema com um texto (convite de amizade, docs/05 §4.12). */
class ShareChannel(private val activity: Activity) {
    fun register(messenger: BinaryMessenger) {
        MethodChannel(messenger, NAME).setMethodCallHandler { call, result ->
            val text = call.arguments as? String
            if (call.method != "text" || text == null) {
                result.notImplemented()
                return@setMethodCallHandler
            }
            val send = Intent(Intent.ACTION_SEND)
                .setType("text/plain")
                .putExtra(Intent.EXTRA_TEXT, text)
            val opened = try {
                activity.startActivity(Intent.createChooser(send, null))
                true
            } catch (_: ActivityNotFoundException) {
                false
            }
            result.success(opened)
        }
    }

    private companion object {
        const val NAME = "limiar/share"
    }
}
