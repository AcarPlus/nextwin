package com.acarplus.nextwin.core

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.put
import java.io.IOException
import java.security.MessageDigest
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong
import kotlin.concurrent.thread

data class Progress(
    val doneBytes: Long = 0,
    val totalBytes: Long = 0,
    val doneFiles: Int = 0,
    val totalFiles: Int = 0,
    val failed: Int = 0,
    val speed: Long = 0,
    val secondsLeft: Long = -1,
    val current: String = "",
    val reconnecting: Boolean = false,
) {
    val fraction: Float
        get() = if (totalBytes <= 0) 0f else (doneBytes.toDouble() / totalBytes).coerceIn(0.0, 1.0).toFloat()
}

/** How a transfer ended: [trouble] null = every file was handled. */
data class Outcome(
    val trouble: Trouble?,
    val saved: Int,
    val skipped: Int,
    val failed: List<FailedItem>,
    val bytes: Long,
    val remaining: Int,
)

/**
 * The phone's side of PROTOCOL.md for one session. All calls block; only [cancel], [interrupt] and [progress] may be
 * called from another thread. Order: connect, plan, transfer; after a lost connection: resume.
 */
class BackupClient(
    link: PairingLink,
    device: String,
    deviceName: String,
    private val source: MediaSource,
    makers: List<SocketMaker> = listOf(SocketMaker { java.net.Socket() }),
    private val config: Config = Config(),
) {
    data class Config(
        val workers: Int = 3,
        val buffer: Int = 512 * 1024,
        val connectTimeout: Int = 3_000,
        val pingEvery: Long = 10_000,
        val pongLimit: Long = 35_000,
        val stallLimit: Long = 60_000,
        val replyTimeout: Int = 180_000,
        val planTimeout: Long = 300_000,
        val lostAfter: Long = 120_000,
        val backoff: Long = 500,
    )

    private val connector = Connector(link, device, deviceName, makers, config.connectTimeout)
    private val sentRaw = AtomicLong()
    private val speed = SpeedMeter()
    /** The furthest progress shown: a lost connection does not turn it back, the PC keeps what it has. */
    private var furthest = 0L

    @Volatile private var main: Main? = null
    @Volatile private var queue: TransferQueue? = null
    @Volatile private var workers: List<Worker> = emptyList()
    @Volatile private var total = 0
    @Volatile private var transferring = false
    /** Workers are running; only then the main connection outlives a [cancel], for the "finish" message. */
    @Volatile private var sending = false

    @Volatile private var cancelled = false
    @Volatile private var interrupted = false
    @Volatile private var stopped = false
    @Volatile private var diskFull = false
    @Volatile private var fatal: Trouble? = null
    @Volatile private var needsStart = false
    @Volatile private var lastContact = now()

    // ---- before the transfer ----

    fun connect(): Welcome = openMain().connection.welcome

    /** Sends the list and waits for the PC's plan. */
    fun plan(items: List<MediaItem>): BackupPlan {
        val link = liveMain()
        try {
            for (chunk in items.chunked(LIST_SIZE)) {
                link.connection.send(Frames.message("list") { put("items", JsonArray(chunk.map(::describe))) })
            }
            link.connection.send(Frames.message("listEnd"))
        } catch (e: IOException) {
            throw BackupException(whyGone(), e)
        }
        val answer = link.await("plan", config.planTimeout)
        val ids = (answer["need"] as? JsonArray).orEmpty().mapNotNull { (it as? JsonPrimitive)?.contentOrNull }
        val welcome = link.connection.welcome
        return BackupPlan.of(items, ids, answer.long("have").toInt(), answer.long("free", welcome.free), welcome.target)
    }

    private fun start() {
        val link = main ?: throw BackupException(whyGone())
        try {
            link.connection.send(Frames.message("start"))
        } catch (e: IOException) {
            throw BackupException(whyGone(), e)
        }
        link.await("ok", 60_000)
    }

    // ---- the transfer ----

    /** Sends everything in [plan]. Only called after the user agreed. */
    fun transfer(plan: BackupPlan): Outcome {
        val files = TransferQueue(plan.need).also { queue = it }
        total = plan.need.size
        return guarded(files) {
            // The connection may have dropped while the plan was on the screen.
            val ready = main?.dead == false && try {
                start()
                true
            } catch (e: BackupException) {
                if (e.trouble != Trouble.LOST) throw e
                false
            }
            if (!ready) relist(files)
        }
    }

    /** Goes on after [Trouble.LOST] with the files that are left. */
    fun resume(): Outcome {
        val files = checkNotNull(queue) { "nothing to resume" }
        interrupted = false
        fatal = null
        return guarded(files) { relist(files) }
    }

    private fun guarded(files: TransferQueue, begin: () -> Unit): Outcome {
        transferring = true
        val trouble = try {
            begin()
            run(files)
        } catch (e: BackupException) {
            e.trouble
        } finally {
            transferring = false
        }
        return end(files, whyEnded() ?: trouble).also { sending = false }
    }

    /** New main connection, list of the files that are left, start. Always allowed, whatever the PC remembers. */
    private fun relist(files: TransferQueue) {
        main?.connection?.close()
        openMain()
        val left = files.remaining()
        val needed = plan(left).need.mapTo(HashSet()) { it.id }
        start()
        files.reopen(needed)
    }

    private fun run(files: TransferQueue): Trouble? {
        lastContact = now()
        val crew = List(config.workers) { Worker(files) }
        workers = crew
        sending = true
        crew.forEach { it.thread.start() }
        try {
            return supervise(files, crew)
        } finally {
            files.close()
            crew.forEach { it.close() }
            crew.forEach { it.thread.join(10_000) }
            workers = emptyList()
        }
    }

    private fun supervise(files: TransferQueue, crew: List<Worker>): Trouble? {
        var nextPing = now()
        var nextMainTry = 0L
        var mainDelay = config.backoff
        var workerSeen = now()
        var restarts = 0
        while (true) {
            val done = files.awaitDone(minOf(250, config.pingEvery))
            whyEnded()?.let { return it }
            if (done) return null

            if (crew.any { it.connection != null }) workerSeen = now()
            if (now() - lastContact > config.lostAfter || now() - workerSeen > config.lostAfter) return Trouble.LOST

            for (worker in crew) if (worker.stalled()) worker.drop()

            val link = main
            if (needsStart || link == null || link.dead) {
                if (now() < nextMainTry) continue
                try {
                    if (needsStart) {
                        if (++restarts > 3) return Trouble.PROTOCOL
                        restart()
                        needsStart = false
                    } else {
                        openMain()
                    }
                    mainDelay = config.backoff
                    nextPing = now() + config.pingEvery
                } catch (e: BackupException) {
                    if (e.trouble in FATAL) return e.trouble
                    nextMainTry = now() + mainDelay
                    mainDelay = minOf(mainDelay * 2, MAX_BACKOFF)
                }
                continue
            }
            if (now() >= nextPing) {
                nextPing = now() + config.pingEvery
                try {
                    link.connection.send(Frames.message("ping"))
                } catch (_: IOException) {
                    link.connection.close()
                }
            }
            if (now() - link.lastSeen > config.pongLimit) {
                // The network is gone although no socket has noticed: start over on all connections.
                link.connection.close()
                crew.forEach { it.drop() }
            }
        }
    }

    /** A worker was told "state": the PC does not know that the backup has started. */
    private fun restart() {
        main?.connection?.close()
        openMain()
        plan(queue?.remaining().orEmpty())
        start()
    }

    private fun end(files: TransferQueue, trouble: Trouble?): Outcome {
        val totals = files.totals()
        val left = files.remaining().size
        when (trouble) {
            null, Trouble.CANCELLED, Trouble.DISK_FULL -> sayFinish(
                totals.saved, totals.failed.size + if (trouble == Trouble.DISK_FULL) left else 0, trouble == Trouble.CANCELLED,
            )
            else -> Unit
        }
        main?.connection?.close()
        return Outcome(trouble, totals.saved, totals.skipped, totals.failed, totals.doneBytes, left)
    }

    private fun sayFinish(sent: Int, failed: Int, cancel: Boolean) {
        try {
            val link = main?.takeIf { !it.dead } ?: if (cancel) return else openMain()
            link.connection.send(Frames.message("finish") {
                put("sent", sent)
                put("failed", failed)
                put("cancelled", cancel)
            })
            link.await("bye", 8_000)
        } catch (_: IOException) {
            // Every file is already settled on the PC; the goodbye is only a courtesy.
        }
    }

    // ---- from other threads ----

    /** The user pressed Stop, or left before the start. */
    fun cancel() {
        cancelled = true
        halt()
    }

    /** Breaks the transfer off as if the connection was lost; [resume] goes on later. */
    fun interrupt() {
        interrupted = true
        queue?.close()
    }

    private fun halt() {
        connector.shutdown()
        queue?.close()
        workers.forEach { it.close() }
        if (!sending) main?.connection?.close()
    }

    fun progress(): Progress {
        val files = queue ?: return Progress()
        val crew = workers
        val totals = files.totals()
        val all = totals.doneBytes + totals.openBytes
        val sent = totals.doneBytes + crew.sumOf { it.position }
        val (done, rate) = synchronized(speed) {
            furthest = minOf(all, maxOf(furthest, sent))
            furthest to speed.update(now(), sentRaw.get())
        }
        return Progress(
            doneBytes = done,
            totalBytes = all,
            doneFiles = totals.saved + totals.skipped,
            totalFiles = total,
            failed = totals.failed.size,
            speed = rate,
            secondsLeft = SpeedMeter.secondsLeft(all - done, rate),
            current = crew.filter { it.current.isNotEmpty() }.maxByOrNull { it.position }?.current.orEmpty(),
            reconnecting = transferring && crew.isNotEmpty() && crew.none { it.connection != null },
        )
    }

    // ---- connections ----

    private fun whyEnded(): Trouble? = when {
        cancelled -> Trouble.CANCELLED
        stopped -> Trouble.STOPPED_ON_PC
        diskFull -> Trouble.DISK_FULL
        interrupted -> Trouble.LOST
        else -> fatal
    }

    private fun whyGone(): Trouble = whyEnded() ?: Trouble.LOST

    private fun liveMain(): Main = main?.takeIf { !it.dead } ?: openMain()

    private fun openMain(): Main {
        val connection = connector.open(Connector.MAIN)
        lastContact = now()
        val link = Main(connection)
        main = link
        if (cancelled && !sending) {
            connection.close()
            throw BackupException(Trouble.CANCELLED)
        }
        return link
    }

    private inner class Main(val connection: Connection) {
        private val answers = LinkedBlockingQueue<JsonObject>()
        @Volatile var dead = false
            private set
        @Volatile var lastSeen = now()
            private set

        init {
            thread(name = "nextwin-main", isDaemon = true) {
                try {
                    while (true) {
                        val message = connection.receive(0)
                        lastSeen = now()
                        lastContact = lastSeen
                        when (message.type) {
                            "pong" -> Unit
                            "stop" -> {
                                stopped = true
                                halt()
                                break
                            }
                            else -> answers.put(message)
                        }
                    }
                } catch (_: IOException) {
                } finally {
                    dead = true
                    connection.close()
                    answers.put(GONE)
                }
            }
        }

        fun await(type: String, timeout: Long): JsonObject {
            val end = now() + timeout
            while (true) {
                val message = answers.poll(maxOf(0, end - now()), TimeUnit.MILLISECONDS)
                if (message == null || message === GONE) {
                    connection.close()
                    throw BackupException(whyGone())
                }
                if (message.type == type) return message
                if (message.type == "error") {
                    connection.close()
                    throw BackupException(if (message.text("code") == "space") Trouble.DISK_FULL else Trouble.PROTOCOL)
                }
            }
        }
    }

    private class LocalReadException(cause: Throwable? = null) : Exception(cause)

    private inner class Worker(private val files: TransferQueue) {
        val thread = thread(start = false, name = "nextwin-worker-${COUNTER.incrementAndGet()}", isDaemon = true) { work() }

        @Volatile var connection: Connection? = null
            private set
        @Volatile var position = 0L
            private set
        @Volatile var current = ""
            private set
        @Volatile private var writingSince = 0L
        @Volatile private var closing = false
        private val buffer = ByteArray(config.buffer)

        fun stalled(): Boolean = writingSince.let { it != 0L && now() - it > config.stallLimit }

        fun drop() {
            connection?.close()
        }

        fun close() {
            closing = true
            drop()
        }

        private fun work() {
            var delay = config.backoff
            while (!closing && !files.isDone) {
                val link = connection ?: try {
                    connector.open(Connector.WORKER).also { connection = it; lastContact = now() }
                } catch (e: BackupException) {
                    if (e.trouble in FATAL) {
                        fatal = e.trouble
                        files.close()
                        return
                    }
                    files.awaitDone(delay)
                    delay = minOf(delay * 2, MAX_BACKOFF)
                    continue
                }
                if (closing) break
                val item = files.take() ?: break
                current = item.name
                val keep = try {
                    send(link, item)
                } catch (_: IOException) {
                    if (closing) files.giveBack(item) else files.dropped(item)
                    false
                }
                writingSince = 0
                position = 0
                current = ""
                if (keep) {
                    delay = config.backoff
                } else {
                    link.close()
                    connection = null
                    if (!closing) files.awaitDone(delay)
                    delay = minOf(delay * 2, MAX_BACKOFF)
                }
            }
            connection?.close()
            connection = null
        }

        /** True = the connection can be used for the next file. An IOException always means the connection. */
        private fun send(link: Connection, item: MediaItem): Boolean {
            val media = try {
                source.open(item)
            } catch (_: Exception) {
                files.fail(item, FailReason.UNREADABLE)
                return true
            }
            media.use {
                val size = media.length
                if (size <= 0) {
                    files.fail(item, FailReason.UNREADABLE)
                    return true
                }
                link.send(Frames.message("file") {
                    describe(item, size).forEach { (name, value) -> put(name, value) }
                })
                val answer = receive(link)
                if (answer.type != "go") return settle(item, answer, size)
                val offset = answer.long("offset")
                if (offset !in 0..size) throw ProtocolException("bad offset")
                files.resumedAt(item, offset)
                val hash = try {
                    stream(link, media, offset, size)
                } catch (_: LocalReadException) {
                    // The PC still waits for bytes that will never come: only a new connection helps.
                    files.unreadable(item)
                    return false
                }
                link.send(Frames.message("done") { put("sha256", hash) })
                return settle(item, receive(link), size)
            }
        }

        private fun receive(link: Connection): JsonObject {
            writingSince = 0
            return link.receive(config.replyTimeout).also { lastContact = now() }
        }

        private fun settle(item: MediaItem, answer: JsonObject, size: Long): Boolean {
            // Cleared first: otherwise the bytes would be counted twice for a moment.
            position = 0
            when (answer.type) {
                "saved" -> files.saved(item, size)
                "skip" -> files.skipped(item)
                "bad" -> files.bad(item)
                "stop" -> {
                    files.giveBack(item)
                    stopped = true
                    halt()
                }
                "error" -> when (answer.text("code")) {
                    "space" -> {
                        files.giveBack(item)
                        diskFull = true
                        files.close()
                    }
                    "state" -> {
                        files.giveBack(item)
                        needsStart = true
                        return false
                    }
                    "io" -> files.fail(item, FailReason.DISK_ERROR)
                    "path" -> files.fail(item, FailReason.BAD_PATH)
                    else -> files.fail(item, FailReason.REFUSED)
                }
                else -> throw ProtocolException("unexpected answer")
            }
            return true
        }

        private fun stream(link: Connection, media: OpenMedia, offset: Long, size: Long): String {
            val digest = MessageDigest.getInstance("SHA-256")
            var at = 0L
            while (at < size) {
                val limit = if (at < offset) offset - at else size - at
                val count = try {
                    media.stream.read(buffer, 0, minOf(buffer.size.toLong(), limit).toInt())
                } catch (e: Exception) {
                    throw LocalReadException(e)
                }
                if (count <= 0) throw LocalReadException()
                digest.update(buffer, 0, count)
                if (at >= offset) {
                    writingSince = now()
                    link.sendRaw(buffer, count)
                    writingSince = 0
                    sentRaw.addAndGet(count.toLong())
                }
                at += count
                position = at
            }
            return digest.digest().joinToString("") { "%02x".format(it) }
        }
    }

    private fun describe(item: MediaItem): JsonObject = describe(item, item.size)

    private fun describe(item: MediaItem, size: Long): JsonObject = buildJsonObject {
        put("id", item.id)
        put("path", item.path)
        put("size", size)
        put("time", item.time)
        put("taken", item.taken)
    }

    companion object {
        private const val LIST_SIZE = 500
        private const val MAX_BACKOFF = 5_000L
        private val FATAL = setOf(
            Trouble.WRONG_CODE, Trouble.OTHER_DEVICE, Trouble.VERSION, Trouble.STOPPED_ON_PC, Trouble.CANCELLED,
        )
        private val GONE = JsonObject(emptyMap())
        private val COUNTER = AtomicInteger()
        private fun now() = System.nanoTime() / 1_000_000
    }
}
