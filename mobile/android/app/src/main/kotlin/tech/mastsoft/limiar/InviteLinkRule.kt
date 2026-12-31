package tech.mastsoft.limiar

/**
 * Filtro estrito na entrada do Android App Link (S1-T9b, docs/03 §3.10.3 e §3.11.2).
 * Aceita só /amigo e /sala (com e sem barra antes do #) do domínio do site com código canônico de
 * 10 caracteres Crockford. O Dart ainda passa o texto pelos leitores de convite. Nada vai para log.
 */
internal object InviteLinkRule {
    private const val SITE_HOST = "limiar.mastsoft.tech"
    private val PREFIXES = listOf(
        "https://$SITE_HOST/amigo#",
        "https://$SITE_HOST/amigo/#",
        "https://$SITE_HOST/sala#",
        "https://$SITE_HOST/sala/#",
    )
    private val CANONICAL_CODE = Regex("^[0-9A-HJKMNP-TV-Z]{10}$")

    fun accept(raw: String?): String? {
        if (raw == null) return null
        for (prefix in PREFIXES) {
            if (raw.length == prefix.length + 10 &&
                raw.startsWith(prefix) &&
                CANONICAL_CODE.matches(raw.substring(prefix.length))
            ) {
                return raw
            }
        }
        return null
    }
}
