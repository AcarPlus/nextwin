package com.acarplus.nextwin.core

import java.net.URLDecoder
import java.util.Base64

/** What the QR code says: where the PC listens and how to recognise it. The key lives in memory only. */
class PairingLink(
    val hosts: List<String>,
    val port: Int,
    val key: String,
    val fingerprint: ByteArray,
    val pcName: String,
) {
    /** Never prints the key. */
    override fun toString() = "PairingLink($pcName, ${hosts.size} address(es), port $port)"

    enum class Problem { NOT_NEXTWIN, NEWER_VERSION, DAMAGED }

    sealed interface Result {
        data class Ok(val link: PairingLink) : Result
        data class Bad(val problem: Problem) : Result
    }

    companion object {
        const val VERSION = 1
        private const val PREFIX = "nextwin://pair?"

        fun parse(text: String?): Result {
            val raw = text?.trim().orEmpty()
            if (!raw.startsWith(PREFIX, ignoreCase = true)) return Result.Bad(Problem.NOT_NEXTWIN)
            val query = HashMap<String, String>()
            for (part in raw.substring(PREFIX.length).substringBefore('#').split('&')) {
                val eq = part.indexOf('=')
                if (eq <= 0) continue
                val value = try {
                    URLDecoder.decode(part.substring(eq + 1), "UTF-8")
                } catch (_: IllegalArgumentException) {
                    return Result.Bad(Problem.DAMAGED)
                }
                query.putIfAbsent(part.substring(0, eq), value)
            }
            val version = query["v"]?.toIntOrNull() ?: return Result.Bad(Problem.DAMAGED)
            if (version != VERSION) return Result.Bad(Problem.NEWER_VERSION)
            val hosts = query["h"].orEmpty().split(',').map { it.trim() }.filter(::isLocalIpv4).distinct().take(3)
            val port = query["p"]?.toIntOrNull()?.takeIf { it in 1..65535 }
            val key = query["k"]?.takeIf { decode(it)?.size == 16 }
            val print = query["f"]?.let(::decode)?.takeIf { it.size == 32 }
            if (hosts.isEmpty() || port == null || key == null || print == null) return Result.Bad(Problem.DAMAGED)
            return Result.Ok(PairingLink(hosts, port, key, print, query["n"].orEmpty().trim().take(64).ifEmpty { "PC" }))
        }

        private fun decode(text: String): ByteArray? = try {
            Base64.getUrlDecoder().decode(text)
        } catch (_: IllegalArgumentException) {
            null
        }

        /**
         * Only addresses of a local network are accepted: a link planted on a web page must not be able
         * to point the gallery at a server on the internet.
         */
        internal fun isLocalIpv4(host: String): Boolean {
            val parts = host.split('.')
            if (parts.size != 4 || parts.any { it.isEmpty() || it.length > 3 || !it.all { c -> c in '0'..'9' } }) return false
            val (a, b) = parts.map { it.toInt() }.also { if (it.any { n -> n > 255 }) return false }
            return a == 10 || a == 127 || (a == 172 && b in 16..31) || (a == 192 && b == 168) ||
                (a == 169 && b == 254) || (a == 100 && b in 64..127)
        }
    }
}
