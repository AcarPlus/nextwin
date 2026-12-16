package com.acarplus.nextwin.core

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.put
import java.io.ByteArrayOutputStream
import java.io.Closeable
import java.io.File
import java.io.InputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.Socket
import java.security.KeyStore
import java.security.MessageDigest
import java.util.Base64
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLServerSocket
import kotlin.concurrent.thread

/** The PC side of PROTOCOL.md, small and with switches for things that go wrong. */
class FakePc(private val already: Set<String> = emptySet()) : Closeable {
    val key: String = Base64.getUrlEncoder().withoutPadding().encodeToString(ByteArray(16) { 5 })
    val saved = ConcurrentHashMap<String, ByteArray>()
    val listSizes = CopyOnWriteArrayList<Int>()
    val offsets = CopyOnWriteArrayList<Long>()
    val pings = AtomicInteger()
    val starts = AtomicInteger()
    val workersSeen = AtomicInteger()
    @Volatile var finish: JsonObject? = null
    @Volatile var owner: String? = null

    /** Closes the worker connection after this many bytes of the file, once per id. */
    val dropAt = ConcurrentHashMap<String, Int>()
    val badTimes = ConcurrentHashMap<String, Int>()
    val errors = ConcurrentHashMap<String, String>()
    @Volatile var slowMillis = 0L
    @Volatile var dropMainAfterPlan = false
    @Volatile var forgetStartOnce = false
    @Volatile var deaf = false

    private val partial = ConcurrentHashMap<String, ByteArray>()
    private val open = CopyOnWriteArrayList<Socket>()
    @Volatile private var started = false
    @Volatile private var mainOut: OutputStream? = null
    private val server =
        context.serverSocketFactory.createServerSocket(0, 50, InetAddress.getByName("127.0.0.1")) as SSLServerSocket
    private val port: Int = server.localPort

    init {
        thread(isDaemon = true) {
            while (!server.isClosed) {
                val socket = runCatching { server.accept() }.getOrNull() ?: continue
                open += socket
                if (deaf) socket.close() else thread(isDaemon = true) { runCatching { serve(socket) }; socket.close() }
            }
        }
    }

    fun link(key: String = this.key, print: ByteArray = fingerprint) =
        PairingLink(listOf("127.0.0.1"), port, key, print, "TEST")

    fun dropEverything() = open.forEach { runCatching { it.close() } }

    fun stopFromPc() {
        Frames.write(mainOut!!, Frames.message("stop"))
        dropEverything()
    }

    override fun close() {
        server.close()
        dropEverything()
    }

    private fun refuse(out: OutputStream, code: String) = Frames.write(out, Frames.message("error") { put("code", code) })

    private fun serve(socket: Socket) {
        val input = socket.getInputStream().buffered()
        val out = socket.getOutputStream()
        val hello = Frames.read(input)
        check(hello.type == "hello" && hello.long("v") == 1L)
        if (hello.text("key") != key) return refuse(out, "key")
        if (owner != null && owner != hello.text("device")) return refuse(out, "device")
        owner = hello.text("device")
        Frames.write(out, Frames.message("welcome") {
            put("pc", "TEST")
            put("target", "D:\\Photos")
            put("free", 1L shl 40)
            put("unknown", 1)
        })
        if (hello.text("role") == "main") serveMain(socket, input, out) else serveWorker(input, out)
    }

    private fun serveMain(socket: Socket, input: InputStream, out: OutputStream) {
        mainOut = out
        val sizes = LinkedHashMap<String, Long>()
        while (true) {
            val message = Frames.read(input)
            when (message.type) {
                "list" -> message["items"]!!.jsonArray.also { listSizes += it.size }.forEach {
                    sizes[it.jsonObject.text("id")] = it.jsonObject.long("size")
                }
                "listEnd" -> {
                    val need = sizes.keys.filter { it !in already && !saved.containsKey(it) }
                    Frames.write(out, Frames.message("plan") {
                        put("need", JsonArray(need.map(::JsonPrimitive)))
                        put("needBytes", need.sumOf { sizes[it]!! })
                        put("have", sizes.size - need.size)
                        put("free", 1L shl 40)
                    })
                    if (dropMainAfterPlan) {
                        dropMainAfterPlan = false
                        socket.close()
                    }
                }
                "start" -> {
                    starts.incrementAndGet()
                    started = !forgetStartOnce
                    forgetStartOnce = false
                    Frames.write(out, Frames.message("ok"))
                }
                "ping" -> {
                    pings.incrementAndGet()
                    Frames.write(out, Frames.message("pong"))
                }
                "finish" -> {
                    finish = message
                    Frames.write(out, Frames.message("bye"))
                }
            }
        }
    }

    private fun serveWorker(input: InputStream, out: OutputStream) {
        workersSeen.incrementAndGet()
        while (true) {
            val file = Frames.read(input)
            check(file.type == "file")
            val id = file.text("id")
            val size = file.long("size").toInt()
            val error = if (!started) "state" else errors[id]
            if (error != null) {
                refuse(out, error)
                continue
            }
            if (saved.containsKey(id)) {
                Frames.write(out, Frames.message("skip"))
                continue
            }
            val kept = partial.remove(id) ?: ByteArray(0)
            offsets += kept.size.toLong()
            Frames.write(out, Frames.message("go") { put("offset", kept.size) })
            val body = ByteArrayOutputStream().apply { write(kept) }
            val limit = dropAt.remove(id)
            val buffer = ByteArray(16 * 1024)
            try {
                while (body.size() < size) {
                    if (slowMillis > 0) Thread.sleep(slowMillis)
                    val n = input.read(buffer, 0, minOf(buffer.size, size - body.size()))
                    if (n < 0) break
                    body.write(buffer, 0, n)
                    if (limit != null && body.size() >= limit) break
                }
            } finally {
                if (body.size() < size) partial[id] = body.toByteArray()
            }
            if (body.size() < size) return
            val done = Frames.read(input)
            check(done.type == "done")
            val hash = MessageDigest.getInstance("SHA-256").digest(body.toByteArray()).joinToString("") { "%02x".format(it) }
            val bad = badTimes[id] ?: 0
            if (bad > 0) badTimes[id] = bad - 1
            if (hash != done.text("sha256") || bad > 0) {
                Frames.write(out, Frames.message("bad"))
            } else {
                saved[id] = body.toByteArray()
                Frames.write(out, Frames.message("saved"))
            }
        }
    }

    companion object {
        private const val PASS = "test-only"

        private val store: KeyStore by lazy {
            val file = File.createTempFile("nextwin-test", ".p12").apply { delete(); deleteOnExit() }
            val run = ProcessBuilder(
                File(System.getProperty("java.home"), "bin/keytool").path,
                "-genkeypair", "-alias", "pc", "-keyalg", "EC", "-groupname", "secp256r1", "-dname", "CN=nextwin",
                "-validity", "2", "-storetype", "PKCS12", "-keystore", file.path, "-storepass", PASS,
            ).redirectErrorStream(true).start()
            val log = run.inputStream.bufferedReader().readText()
            check(run.waitFor() == 0) { log }
            KeyStore.getInstance("PKCS12").apply { file.inputStream().use { load(it, PASS.toCharArray()) } }
        }
        val fingerprint: ByteArray by lazy {
            MessageDigest.getInstance("SHA-256").digest(store.getCertificate("pc").encoded)
        }
        private val context: SSLContext by lazy {
            val keys = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm())
            keys.init(store, PASS.toCharArray())
            SSLContext.getInstance("TLS").apply { init(keys.keyManagers, null, null) }
        }
    }
}
