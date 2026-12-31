package tech.mastsoft.limiar

import android.app.Activity
import android.content.ComponentName
import android.content.Intent
import android.os.Bundle

/**
 * Activity de passagem para App Links (S1-T9b, SEC-S1-130, SEC-S1-131, SEC-S1-141).
 *
 * Exportada apenas para receber `ACTION_VIEW` de `/amigo` e `/sala`: trata toda entrada como
 * hostil, não lê extras, ignora histórico/recentes e nunca grava o código em log nem em disco.
 * Link válido vai só para a memória ([InviteLinkChannel.offer]) e traz a tarefa principal do
 * Limiar à frente com `MAIN`/`LAUNCHER` + `FLAG_ACTIVITY_NEW_TASK`, preservando a única
 * `MainActivity` e qualquer tela aberta por cima dela (pagamento/anúncio).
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
}
