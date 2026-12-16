package com.acarplus.nextwin.core

import kotlinx.serialization.json.put
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.EOFException
import java.util.Locale
import kotlin.concurrent.thread

class CoreTest {
    private fun item(id: String, size: Long = 10, time: Long = 0, taken: Long = 0, video: Boolean = false) =
        MediaItem(id, "DCIM/$id", size, time, taken, video)

    private fun read(vararg bytes: Int) = Frames.read(ByteArrayInputStream(ByteArray(bytes.size) { bytes[it].toByte() }))

    @Test fun frameRoundTrip() {
        val out = ByteArrayOutputStream()
        Frames.write(out, Frames.message("file") { put("path", "DCIM/Çiğdem 🌷.jpg"); put("size", 5_000_000_000) })
        Frames.write(out, Frames.message("ping"))
        val input = ByteArrayInputStream(out.toByteArray())
        val first = Frames.read(input)
        assertEquals("file", first.type)
        assertEquals("DCIM/Çiğdem 🌷.jpg", first.text("path"))
        assertEquals(5_000_000_000, first.long("size"))
        assertEquals("ping", Frames.read(input).type)
        assertThrows(EOFException::class.java) { Frames.read(input) }
    }

    @Test fun frameLengthIsBigEndian() {
        val out = ByteArrayOutputStream()
        Frames.write(out, Frames.message("ping"))
        assertEquals(listOf<Byte>(0, 0, 0, 12), out.toByteArray().take(4))
    }

    @Test fun frameRefusesNonsense() {
        assertThrows(ProtocolException::class.java) { read(0x7f, 0, 0, 0) }
        assertThrows(ProtocolException::class.java) { read(0xff, 0xff, 0xff, 0xff) }
        assertThrows(ProtocolException::class.java) { read(0, 0, 0, 2, '['.code, ']'.code) }
        assertThrows(ProtocolException::class.java) { read(0, 0, 0, 2, '{'.code, '}'.code) }
        assertThrows(ProtocolException::class.java) { read(0, 0, 0, 2, '{'.code, 'x'.code) }
        assertThrows(EOFException::class.java) { read(0, 0, 0, 9, '{'.code) }
    }

    @Test fun planKeepsOnlyListedFiles() {
        val listed = listOf(item("i1", 5), item("v2", 7, video = true), item("i3", 1))
        val plan = BackupPlan.of(listed, listOf("v2", "i1", "i1", "i99"), 1, 100, "D:\\Photos")
        assertEquals(listOf("v2", "i1"), plan.need.map { it.id })
        assertEquals(12, plan.bytes)
        assertEquals(KindCount(1, 5), plan.photos)
        assertEquals(KindCount(1, 7), plan.videos)
        assertTrue(plan.fits)
        assertFalse(plan.copy(free = 11).fits)
    }

    @Test fun bigFilesFirstThenByDate() {
        val big = TransferQueue.BIG + 1
        val order = TransferQueue.order(
            listOf(item("new", time = 30), item("big", big), item("old", time = 90, taken = 10), item("huge", big * 3)),
        )
        assertEquals(listOf("huge", "big", "old", "new"), order.map { it.id })
    }

    @Test fun queueWaitsForRunningFiles() {
        val queue = TransferQueue(listOf(item("a")))
        val a = queue.take()!!
        var second: MediaItem? = null
        val waiting = thread { second = queue.take() }
        Thread.sleep(50)
        assertTrue(waiting.isAlive)
        queue.dropped(a)
        waiting.join(2000)
        assertEquals("a", second?.id)
        queue.saved(a, 10)
        assertNull(queue.take())
        assertTrue(queue.isDone)
    }

    @Test fun badHashIsTriedOnceMore() {
        val queue = TransferQueue(listOf(item("a")))
        queue.bad(queue.take()!!)
        assertFalse(queue.isDone)
        queue.bad(queue.take()!!)
        assertTrue(queue.isDone)
        assertEquals(FailReason.DAMAGED, queue.totals().failed.single().reason)
    }

    @Test fun droppedFileIsGivenUpOnlyWithoutProgress() {
        val queue = TransferQueue(listOf(item("a")))
        repeat(20) {
            val a = queue.take()!!
            queue.resumedAt(a, it + 1L)
            queue.dropped(a)
        }
        assertFalse(queue.isDone)
        repeat(7) { queue.take()?.let(queue::dropped) }
        assertEquals(FailReason.CONNECTION, queue.totals().failed.single().reason)
    }

    @Test fun reopenDropsWhatArrived() {
        val queue = TransferQueue(listOf(item("a"), item("b")))
        queue.giveBack(queue.take()!!)
        queue.close()
        assertNull(queue.take())
        queue.reopen(setOf("b"))
        assertEquals(1, queue.totals().skipped)
        assertEquals(10, queue.totals().openBytes)
        assertEquals("b", queue.take()?.id)
    }

    @Test fun speedIsAnAverageOfTheWindow() {
        val meter = SpeedMeter(1000)
        assertEquals(0, meter.update(0, 0))
        assertEquals(1000, meter.update(500, 500))
        assertEquals(1000, meter.update(1000, 1000))
        meter.update(2000, 1000)
        assertEquals(0, meter.update(3000, 1000))
        assertEquals(-1, SpeedMeter.secondsLeft(100, 0))
        assertEquals(0, SpeedMeter.secondsLeft(0, 0))
        assertEquals(10, SpeedMeter.secondsLeft(1_000_000, 100_000))
    }

    @Test fun numbersFollowTheLanguage() {
        val tr = Format(Locale.forLanguageTag("tr"))
        val en = Format(Locale.ENGLISH)
        assertEquals("1.234", tr.count(1234))
        assertEquals("12,3 GB", tr.bytes((12.3 * 1024 * 1024 * 1024).toLong()))
        assertEquals("12.3 GB", en.bytes((12.3 * 1024 * 1024 * 1024).toLong()))
        assertEquals("512 B", en.bytes(512))
        assertEquals("148 MB", en.bytes(148L * 1024 * 1024))
    }
}
