package tech.mastsoft.limiar

import android.content.Context
import android.media.AudioManager
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodChannel

/** Diz ao Dart se outro app está tocando áudio, para a trilha não tocar por cima (docs/05 §6). */
class AudioChannel(private val context: Context) {
    fun register(messenger: BinaryMessenger) {
        MethodChannel(messenger, NAME).setMethodCallHandler { call, result ->
            if (call.method != "otherAudioPlaying") {
                result.notImplemented()
                return@setMethodCallHandler
            }
            // A trilha e os efeitos saem no fluxo de toque, então não contam aqui.
            val active = try {
                (context.getSystemService(Context.AUDIO_SERVICE) as? AudioManager)
                    ?.isMusicActive ?: false
            } catch (_: Exception) {
                false
            }
            result.success(active)
        }
    }

    private companion object {
        const val NAME = "limiar/audio"
    }
}
