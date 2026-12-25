package tech.mastsoft.limiar

import android.app.Activity
import com.google.android.gms.games.AuthenticationResult
import com.google.android.gms.games.GamesSignInClient
import com.google.android.gms.games.PlayGames
import com.google.android.gms.tasks.Task
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodChannel

/**
 * Canal `tech.mastsoft.limiar/store_account` (docs/05 §4.8.5, D-209).
 *
 * Só a prova do 03 §3.8.1 sai daqui: o código de uso único do servidor, sem escopo extra (e-mail e
 * perfil abririam tela de consentimento). Nada do jogador (nome, foto, id) é lido, e nada é registrado:
 * a mensagem de um erro da plataforma pode trazer dado dele. Sem os ids no build, tudo responde
 * "indisponível" (o SDK nem foi inicializado).
 */
class StoreAccountChannel(private val activity: Activity) {
    fun register(messenger: BinaryMessenger) {
        val serverClientId = activity.getString(R.string.play_games_server_client_id)
        val configured = activity.getString(R.string.play_games_app_id).isNotEmpty() &&
            serverClientId.isNotEmpty()
        MethodChannel(messenger, NAME).setMethodCallHandler { call, result ->
            when (call.method) {
                "signedIn" ->
                    if (configured) reply(client().isAuthenticated, result) else result.success(UNAVAILABLE)
                "signIn" ->
                    if (configured) reply(client().signIn(), result) else result.success(UNAVAILABLE)
                "proof" ->
                    if (!configured) {
                        result.success(null)
                    } else {
                        client().requestServerSideAccess(serverClientId, false).addOnCompleteListener { task ->
                            val code = if (task.isSuccessful) task.result else null
                            result.success(if (code.isNullOrEmpty()) null else mapOf("authCode" to code))
                        }
                    }
                else -> result.notImplemented()
            }
        }
    }

    private fun client(): GamesSignInClient = PlayGames.getGamesSignInClient(activity)

    private fun reply(task: Task<AuthenticationResult>, result: MethodChannel.Result) {
        task.addOnCompleteListener {
            result.success(
                when {
                    !it.isSuccessful -> UNAVAILABLE
                    it.result.isAuthenticated -> "signedIn"
                    else -> "declined"
                },
            )
        }
    }

    private companion object {
        const val NAME = "tech.mastsoft.limiar/store_account"
        const val UNAVAILABLE = "unavailable"
    }
}
