package tech.mastsoft.limiar

import android.app.Activity
import com.google.android.gms.tasks.Task
import com.google.android.play.agesignals.AgeSignalsAccessRequest
import com.google.android.play.agesignals.AgeSignalsManagerFactory
import com.google.android.play.agesignals.AgeSignalsRequest
import com.google.android.play.agesignals.model.AgeSignalsStatus
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodChannel

/**
 * Canal `tech.mastsoft.limiar/age_signal` (docs/05 §4.9.4, D-213).
 *
 * Só `adult`, `minor` ou `none` sai daqui: os limites de idade e o resto da resposta da loja ficam
 * nesta classe, e nada é registrado nem guardado. Qualquer falha vale `none`.
 */
class AgeSignalChannel(private val activity: Activity) {
    fun register(messenger: BinaryMessenger) {
        MethodChannel(messenger, NAME).setMethodCallHandler { call, result ->
            when (call.method) {
                "check" -> check { result.success(it) }
                else -> result.notImplemented()
            }
        }
    }

    /** [reply] é chamado uma vez só. */
    private fun check(reply: (String) -> Unit) {
        val manager = attempt { AgeSignalsManagerFactory.create(activity.applicationContext) }
        // pode abrir a tela do Play que pede a autorização
        val access = attempt {
            manager?.requestAgeSignalsAccess(
                AgeSignalsAccessRequest.builder().setActivity(activity).build(),
            )
        }
        whenDone(access) { shared ->
            val signals = if (shared?.ageSignalsStatus() == AgeSignalsStatus.SHARED) {
                attempt { manager?.checkAgeSignals(AgeSignalsRequest.builder().build()) }
            } else {
                null
            }
            whenDone(signals) { reply(ageSignal(it?.ageLower(), it?.ageUpper())) }
        }
    }

    /** Resultado da tarefa, ou `null` se ela falhou ou nem começou. */
    private fun <T> whenDone(task: Task<T>?, next: (T?) -> Unit) {
        if (task == null) return next(null)
        task.addOnCompleteListener { next(if (it.isSuccessful) it.result else null) }
    }

    private fun <T> attempt(block: () -> T?): T? = try {
        block()
    } catch (_: Exception) {
        null
    }

    private companion object {
        const val NAME = "tech.mastsoft.limiar/age_signal"
    }
}
