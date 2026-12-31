package tech.mastsoft.limiar

import android.app.Activity
import android.app.ActivityManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Bundle

/**
 * Activity de passagem para App Links (S1-T9b, SEC-S1-130, SEC-S1-131, SEC-S1-141, SEC-S1-142).
 *
 * Exportada apenas para receber `ACTION_VIEW` de `/amigo` e `/sala`: trata toda entrada como
 * hostil, não lê extras, ignora histórico/recentes e nunca grava o código em log nem em disco.
 * Link válido vai só para a memória ([InviteLinkChannel.offer]) e traz a tarefa já aberta da
 * `MainActivity` à frente via `appTasks.moveToFront()` (preservando uma única `MainActivity` e
 * telas por cima mesmo quando aberta direto pelo componente sem `MAIN`); só abre uma nova tarefa
 * `MAIN`/`LAUNCHER` se não houver nenhuma viva.
 */
class InviteLinkActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        try {
            handle(intent)
        } finally {
            finish()
        }
    }

    private fun handle(incoming: Intent?) {
        if (incoming == null) return
        if (incoming.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0) return
        if (incoming.action != Intent.ACTION_VIEW) return
        // Não lê extras: qualquer extra enviado por outro app é ignorado.
        val raw = try {
            incoming.dataString
        } catch (_: RuntimeException) {
            null
        }
        val link = InviteLinkRule.accept(raw) ?: return
        InviteLinkChannel.offer(link)
        if (bringExistingTaskToFront()) return
        val launch = Intent(Intent.ACTION_MAIN).apply {
            addCategory(Intent.CATEGORY_LAUNCHER)
            component = ComponentName(this@InviteLinkActivity, MainActivity::class.java)
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        try {
            startActivity(launch)
        } catch (_: RuntimeException) {
            // Se o sistema recusar abrir agora, o link já está em memória para a próxima abertura.
        }
    }

    /** Traz a tarefa viva da MainActivity à frente sem criar outra cópia (SEC-S1-142). */
    private fun bringExistingTaskToFront(): Boolean {
        val manager = getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager ?: return false
        val mainName = MainActivity::class.java.name
        val selfTaskId = taskId
        val tasks = try {
            manager.appTasks
        } catch (_: RuntimeException) {
            return false
        }
        for (task in tasks) {
            val info = try {
                task.taskInfo
            } catch (_: RuntimeException) {
                continue
            } ?: continue
            val infoTaskId = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                info.taskId
            } else {
                @Suppress("DEPRECATION")
                info.id
            }
            // Ignora a própria tarefa da Activity de passagem e tarefas mortas dos recentes.
            if (infoTaskId == selfTaskId || infoTaskId < 0 || info.numActivities <= 0) continue
            val isMainTask = info.baseActivity?.className == mainName ||
                info.baseIntent.component?.className == mainName
            if (!isMainTask) continue
            try {
                task.moveToFront()
                return true
            } catch (_: RuntimeException) {
                continue
            }
        }
        return false
    }
}
