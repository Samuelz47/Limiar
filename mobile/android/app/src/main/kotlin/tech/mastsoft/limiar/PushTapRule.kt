package tech.mastsoft.limiar

/**
 * O que o toque na notificação leva ao Dart: só o que o servidor pôs em `data`. Sai o que o FCM
 * acrescenta. Valor que não é texto vira `null`, e o Dart recusa a carga inteira.
 */
object PushTapRule {
    private const val MESSAGE_ID = "google.message_id"

    /** Do FCM, e `PROXY_PACKAGE`, que o plugin de compras põe no intent de abertura do app. */
    private val reserved = setOf("from", "collapse_key", "message_type", "PROXY_PACKAGE")

    /** `null`: a abertura não veio de uma notificação do FCM. */
    fun payload(extras: Map<String, Any?>): Map<String, String?>? {
        if (MESSAGE_ID !in extras) return null
        return extras
            .filterKeys { it !in reserved && !it.startsWith("google.") && !it.startsWith("gcm.") }
            .mapValues { it.value as? String }
    }
}
