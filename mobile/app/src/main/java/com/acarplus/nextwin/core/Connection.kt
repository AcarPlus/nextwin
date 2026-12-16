package com.acarplus.nextwin.core

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.put
import java.io.BufferedInputStream
import java.io.Closeable
import java.io.IOException
import java.io.InputStream
import java.net.InetSocketAddress
import java.net.Socket
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLEngine
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.X509ExtendedTrustManager

enum class Trouble {
    WRONG_CODE, OTHER_DEVICE, VERSION, BUSY, WRONG_PC, UNREACHABLE, LOST, STOPPED_ON_PC, DISK_FULL, PROTOCOL, CANCELLED,
}

class BackupException(val trouble: Trouble, cause: Throwable? = null) : IOException(trouble.name, cause)

/** Creates unconnected sockets. Android passes one that is bound to the Wi-Fi network. */
fun interface SocketMaker {
    @Throws(IOException::class)
    fun create(): Socket
}

/** Accepts exactly one certificate: the one whose SHA-256 was in the QR code. No CA, no host name, no exceptions. */
class PinnedTrust(private val fingerprint: ByteArray) : X509ExtendedTrustManager() {
    fun matches(certificate: X509Certificate?): Boolean = certificate != null &&
        MessageDigest.isEqual(MessageDigest.getInstance("SHA-256").digest(certificate.encoded), fingerprint)

    private fun check(chain: Array<out X509Certificate>?) {
        if (!matches(chain?.firstOrNull())) throw CertificateException("unknown certificate")
    }

    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) = check(chain)
    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?, socket: Socket?) = check(chain)
    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?, engine: SSLEngine?) = check(chain)
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = refuse()
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?, socket: Socket?) = refuse()
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?, engine: SSLEngine?) = refuse()
    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
    private fun refuse(): Nothing = throw CertificateException("not a server")
}

data class Welcome(val pc: String, val target: String, val free: Long)

/** One TLS connection that has said hello and was welcomed. */
class Connection internal constructor(
    private val raw: Socket,
    private val tls: SSLSocket,
    private val input: InputStream,
    val welcome: Welcome,
) : Closeable {
    private val output = tls.outputStream

    @Volatile
    var closed = false
        private set

    fun send(message: JsonObject) = synchronized(output) { Frames.write(output, message) }

    fun sendRaw(buffer: ByteArray, count: Int) = output.write(buffer, 0, count)

    /** [timeout] in ms, 0 = wait for ever. */
    fun receive(timeout: Int): JsonObject {
        tls.soTimeout = timeout
        return Frames.read(input)
    }

    /** Closes the TCP socket first: closing TLS politely could wait for a write that is stuck on a dead network. */
    override fun close() {
        closed = true
        runCatching { raw.close() }
        runCatching { tls.close() }
    }
}

/** Opens connections to the PC of one pairing link. */
class Connector(
    private val link: PairingLink,
    private val device: String,
    private val deviceName: String,
    private val makers: List<SocketMaker>,
    private val connectTimeout: Int,
) {
    private val trust = PinnedTrust(link.fingerprint)
    private val factory: SSLSocketFactory =
        SSLContext.getInstance("TLS").apply { init(null, arrayOf(trust), SecureRandom()) }.socketFactory
    private val sendBuffer: Int by lazy(::probeSendBuffer)

    @Volatile
    private var lastGood: Pair<String, SocketMaker>? = null
    private val opening = HashSet<Socket>()
    private var shut = false

    /** Breaks every connection that is still being opened, so that "cancel" does not wait for a timeout. */
    fun shutdown() {
        val sockets = synchronized(opening) { shut = true; opening.toList() }
        sockets.forEach { runCatching { it.close() } }
    }

    fun open(role: String): Connection {
        val routes = makers.flatMap { maker -> link.hosts.map { it to maker } }
        var wrongPc = false
        var last: IOException? = null
        for (route in (listOfNotNull(lastGood) + routes).distinct()) {
            if (synchronized(opening) { shut }) throw BackupException(Trouble.CANCELLED)
            try {
                return open(route.first, route.second, role).also { lastGood = route }
            } catch (e: BackupException) {
                // Another machine answered on this address; the right one may be on the next.
                if (e.trouble != Trouble.WRONG_PC) throw e
                wrongPc = true
            } catch (e: IOException) {
                last = e
            }
        }
        if (synchronized(opening) { shut }) throw BackupException(Trouble.CANCELLED)
        throw BackupException(if (wrongPc) Trouble.WRONG_PC else Trouble.UNREACHABLE, last)
    }

    private fun open(host: String, maker: SocketMaker, role: String): Connection {
        val raw = maker.create()
        synchronized(opening) { if (shut) raw.close() else opening += raw }
        var good = false
        try {
            raw.tcpNoDelay = true
            raw.keepAlive = true
            if (role == WORKER && sendBuffer > 0) raw.sendBufferSize = sendBuffer
            raw.connect(InetSocketAddress(host, link.port), connectTimeout)
            raw.soTimeout = HELLO_TIMEOUT
            val tls = factory.createSocket(raw, host, link.port, true) as SSLSocket
            tls.useClientMode = true
            tls.enabledProtocols = tls.supportedProtocols.filter { it == "TLSv1.2" || it == "TLSv1.3" }.toTypedArray()
            try {
                tls.startHandshake()
            } catch (e: IOException) {
                if (generateSequence<Throwable>(e) { it.cause }.take(8).any { it is CertificateException }) {
                    throw BackupException(Trouble.WRONG_PC, e)
                }
                throw e
            }
            if (!trust.matches(tls.session.peerCertificates.firstOrNull() as? X509Certificate)) {
                throw BackupException(Trouble.WRONG_PC)
            }
            Frames.write(tls.outputStream, Frames.message("hello") {
                put("v", PairingLink.VERSION)
                put("key", link.key)
                put("device", device)
                put("name", deviceName)
                put("role", role)
            })
            val input = BufferedInputStream(tls.inputStream, 64 * 1024)
            val answer = Frames.read(input)
            if (answer.type == "error") {
                throw BackupException(
                    when (answer.text("code")) {
                        "key" -> Trouble.WRONG_CODE
                        "device" -> Trouble.OTHER_DEVICE
                        "version" -> Trouble.VERSION
                        "full" -> Trouble.BUSY
                        else -> Trouble.PROTOCOL
                    },
                )
            }
            if (answer.type == "stop") throw BackupException(Trouble.STOPPED_ON_PC)
            if (answer.type != "welcome") throw ProtocolException("no welcome")
            good = true
            return Connection(
                raw, tls, input, Welcome(answer.text("pc").ifEmpty { link.pcName }, answer.text("target"), answer.long("free")),
            )
        } finally {
            synchronized(opening) { opening -= raw }
            if (!good) runCatching { raw.close() }
        }
    }

    /**
     * A fixed send buffer switches the kernel's own tuning off, so it is only used when the phone really grants a
     * large one; otherwise the socket keeps tuning itself.
     */
    private fun probeSendBuffer(): Int = try {
        makers.first().create().use { it.sendBufferSize = SEND_BUFFER; if (it.sendBufferSize >= SEND_BUFFER) SEND_BUFFER else 0 }
    } catch (_: IOException) {
        0
    }

    companion object {
        const val MAIN = "main"
        const val WORKER = "worker"
        private const val HELLO_TIMEOUT = 12_000
        private const val SEND_BUFFER = 2 * 1024 * 1024
    }
}
