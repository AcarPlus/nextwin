package com.acarplus.nextwin.core

import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.Timeout
import java.io.ByteArrayInputStream
import java.io.IOException
import java.io.InputStream
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread
import kotlin.random.Random

class BackupClientTest {
    @get:Rule val timeout: Timeout = Timeout(40, TimeUnit.SECONDS)

    private val files = LinkedHashMap<String, ByteArray>()
    private val broken = HashSet<String>()
    private val closers = ArrayList<() -> Unit>()
    private val fast = BackupClient.Config(
        buffer = 32 * 1024, connectTimeout = 1000, pingEvery = 100, pongLimit = 3000, lostAfter = 1500, backoff = 30,
    )

    @After fun cleanUp() = closers.forEach { it() }

    private fun pc(already: Set<String> = emptySet()) = FakePc(already).also { closers += it::close }

    private fun add(id: String, size: Int) =
        MediaItem(id, "DCIM/Camera/$id.jpg", size.toLong(), 1_765_000_000_000, 0, id[0] == 'v')
            .also { files[id] = Random(id.hashCode()).nextBytes(size) }

    private val source = MediaSource { item ->
        val bytes = files[item.id] ?: throw IOException("gone")
        val stream: InputStream = if (item.id in broken) {
            object : InputStream() {
                private var left = 5000
                override fun read(): Int = if (left-- > 0) 1 else throw IOException("card removed")
                override fun read(b: ByteArray, off: Int, len: Int): Int {
                    b[off] = read().toByte()
                    return 1
                }
            }
        } else {
            ByteArrayInputStream(bytes)
        }
        OpenMedia(bytes.size.toLong(), stream)
    }

    private fun client(pc: FakePc, link: PairingLink = pc.link(), device: String = "phone") =
        BackupClient(link, device, "Test phone", source, config = fast).also { closers += it::cancel }

    private fun trouble(block: () -> Unit): Trouble? = try {
        block()
        null
    } catch (e: BackupException) {
        e.trouble
    }

    private fun later(millis: Long, block: () -> Unit) = thread { Thread.sleep(millis); block() }

    private fun FakePc.assertHas(items: List<MediaItem>) = items.forEach { assertArrayEquals(it.id, files[it.id], saved[it.id]) }

    @Test fun wholeBackup() {
        val items = (1..40).map { add(if (it % 5 == 0) "v$it" else "i$it", 1000 + it * 7919) }
        val pc = pc(already = setOf("i1", "i2"))
        pc.slowMillis = 2
        val client = client(pc)
        assertEquals(Welcome("TEST", "D:\\Photos", 1L shl 40), client.connect())
        val plan = client.plan(items)
        assertEquals(38, plan.need.size)
        assertEquals(2, plan.have)
        assertEquals(8, plan.videos.count)
        assertEquals("nothing is sent before the user agrees", 0, pc.workersSeen.get() + pc.starts.get())
        val outcome = client.transfer(plan)
        assertNull(outcome.trouble)
        assertEquals(38, outcome.saved)
        assertEquals(plan.bytes, outcome.bytes)
        pc.assertHas(plan.need)
        assertEquals(3, pc.workersSeen.get())
        assertTrue(pc.pings.get() > 0)
        assertEquals(38, pc.finish!!.long("sent"))
        assertEquals("false", pc.finish!!.text("cancelled"))
        assertEquals(1f, client.progress().fraction)
    }

    @Test fun longListGoesInPieces() {
        val items = (1..12_000).map { MediaItem("i$it", "DCIM/Camera/IMG_$it.jpg", 100, 1, 1, false) }
        val pc = pc(already = items.mapTo(HashSet()) { it.id })
        val client = client(pc)
        client.connect()
        val plan = client.plan(items)
        assertEquals(12_000, plan.have)
        assertTrue(plan.need.isEmpty())
        assertEquals(24, pc.listSizes.size)
        assertEquals(500, pc.listSizes.max())
    }

    @Test fun resumesAfterADroppedWorker() {
        val items = listOf(add("v1", 900_000), add("i2", 40_000))
        val pc = pc()
        pc.dropAt["v1"] = 300_000
        val client = client(pc)
        client.connect()
        val plan = client.plan(items)
        val shown = ArrayList<Long>()
        var running = true
        val watcher = thread { while (running) { shown += client.progress().doneBytes; Thread.sleep(1) } }
        val outcome = client.transfer(plan)
        running = false
        watcher.join()
        assertEquals("progress never goes back", shown.sorted(), shown)
        assertNull(outcome.trouble)
        assertEquals(2, outcome.saved)
        assertTrue("continued from an offset", pc.offsets.any { it >= 300_000 })
        pc.assertHas(items)
    }

    @Test fun badHashIsSentAgainOnce() {
        val items = listOf(add("i1", 50_000), add("i2", 50_000), add("i3", 50_000))
        val pc = pc()
        pc.badTimes["i1"] = 1
        pc.badTimes["i2"] = 5
        val client = client(pc)
        client.connect()
        val outcome = client.transfer(client.plan(items))
        assertEquals(2, outcome.saved)
        assertEquals(listOf("i2" to FailReason.DAMAGED), outcome.failed.map { it.item.id to it.reason })
        assertEquals("tried exactly twice", 3, pc.badTimes["i2"])
        assertEquals(1, pc.finish!!.long("failed"))
    }

    @Test fun errorsOfOneFileDoNotStopTheRest() {
        val items = (1..9).map { add("i$it", 30_000) }
        files.remove("i1")
        broken += "i2"
        val pc = pc()
        pc.errors["i3"] = "io"
        pc.errors["i4"] = "path"
        val client = client(pc)
        client.connect()
        val outcome = client.transfer(client.plan(items))
        assertNull(outcome.trouble)
        assertEquals(5, outcome.saved)
        assertEquals(
            mapOf(
                "i1" to FailReason.UNREADABLE, "i2" to FailReason.UNREADABLE,
                "i3" to FailReason.DISK_ERROR, "i4" to FailReason.BAD_PATH,
            ),
            outcome.failed.associate { it.item.id to it.reason },
        )
    }

    @Test fun realLengthWins() {
        val item = add("i1", 20_000).copy(size = 12_345)
        val pc = pc()
        val client = client(pc)
        client.connect()
        assertEquals(1, client.transfer(client.plan(listOf(item))).saved)
        pc.assertHas(listOf(item))
    }

    @Test fun fullDiskEndsTheBackup() {
        val items = (1..20).map { add("i$it", 20_000) }
        val pc = pc()
        items.drop(6).forEach { pc.errors[it.id] = "space" }
        val client = client(pc)
        client.connect()
        val outcome = client.transfer(client.plan(items))
        assertEquals(Trouble.DISK_FULL, outcome.trouble)
        assertEquals(20, outcome.saved + outcome.remaining)
        assertTrue(outcome.remaining >= 14)
        assertEquals(outcome.remaining.toLong(), pc.finish!!.long("failed"))
    }

    @Test fun wrongFingerprintIsRefused() {
        val pc = pc()
        val client = client(pc, pc.link(print = ByteArray(32)))
        assertEquals(Trouble.WRONG_PC, trouble { client.connect() })
        assertNull("the key was not shown to a stranger", pc.owner)
    }

    @Test fun refusals() {
        val pc = pc()
        assertEquals(Trouble.WRONG_CODE, trouble { client(pc, pc.link(key = "AAAAAAAAAAAAAAAAAAAAAA")).connect() })
        client(pc).connect()
        assertEquals(Trouble.OTHER_DEVICE, trouble { client(pc, device = "other").connect() })
        val link = pc.link()
        pc.close()
        assertEquals(Trouble.UNREACHABLE, trouble { client(pc, link).connect() })
    }

    @Test fun survivesLostConnections() {
        val items = (1..6).map { add("i$it", 200_000) }
        val pc = pc()
        pc.slowMillis = 10
        pc.dropMainAfterPlan = true
        val client = client(pc)
        client.connect()
        val plan = client.plan(items)
        Thread.sleep(200)
        later(400) { pc.dropEverything() }
        val outcome = client.transfer(plan)
        assertNull(outcome.trouble)
        assertEquals(6, outcome.saved + outcome.skipped)
        pc.assertHas(items)
    }

    @Test fun startsAgainWhenThePcForgot() {
        val items = (1..4).map { add("i$it", 20_000) }
        val pc = pc()
        pc.forgetStartOnce = true
        val client = client(pc)
        client.connect()
        val outcome = client.transfer(client.plan(items))
        assertNull(outcome.trouble)
        assertEquals(4, outcome.saved)
        assertEquals(2, pc.starts.get())
    }

    @Test fun lostConnectionCanBeResumedLater() {
        val items = (1..12).map { add("i$it", 150_000) }
        val pc = pc()
        pc.slowMillis = 10
        val client = client(pc)
        client.connect()
        val plan = client.plan(items)
        later(300) { pc.deaf = true; pc.dropEverything() }
        val lost = client.transfer(plan)
        assertEquals(Trouble.LOST, lost.trouble)
        assertTrue(lost.remaining > 0)
        assertNull(pc.finish)
        pc.deaf = false
        pc.slowMillis = 0
        val outcome = client.resume()
        assertNull(outcome.trouble)
        assertEquals(12, outcome.saved + outcome.skipped)
        assertEquals(0, outcome.remaining)
        pc.assertHas(items)
    }

    @Test fun cancelSaysFinish() {
        val items = (1..12).map { add("i$it", 300_000) }
        val pc = pc()
        pc.slowMillis = 10
        val client = client(pc)
        client.connect()
        val plan = client.plan(items)
        later(300) { client.cancel() }
        val begin = System.nanoTime()
        val outcome = client.transfer(plan)
        assertEquals(Trouble.CANCELLED, outcome.trouble)
        assertTrue((System.nanoTime() - begin) / 1_000_000 < 5000)
        assertEquals("true", pc.finish!!.text("cancelled"))
        assertTrue(outcome.remaining > 0)
    }

    @Test fun stopFromThePc() {
        val items = (1..12).map { add("i$it", 300_000) }
        val pc = pc()
        pc.slowMillis = 10
        val client = client(pc)
        client.connect()
        val plan = client.plan(items)
        later(300) { pc.stopFromPc() }
        assertEquals(Trouble.STOPPED_ON_PC, client.transfer(plan).trouble)
    }

    @Test fun cancelBeforeThePlan() {
        val pc = pc()
        val client = client(pc)
        client.connect()
        client.cancel()
        assertEquals(Trouble.CANCELLED, trouble { client.plan(listOf(add("i1", 10))) })
        assertFalse(client.progress().reconnecting)
    }
}
