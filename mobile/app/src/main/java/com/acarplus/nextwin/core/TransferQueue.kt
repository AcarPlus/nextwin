package com.acarplus.nextwin.core

import java.util.ArrayDeque

enum class FailReason { UNREADABLE, DISK_ERROR, BAD_PATH, DAMAGED, CONNECTION, REFUSED }

data class FailedItem(val item: MediaItem, val reason: FailReason)

/** Files to send, shared by the workers. A file taken by a worker that lost its connection comes back to the front. */
class TransferQueue(items: List<MediaItem>) {
    private class Tries {
        var bad = 0
        var unreadable = 0
        var drops = 0
        var offset = 0L
    }

    private val lock = Object()
    private val pending = ArrayDeque(order(items))
    private val running = LinkedHashMap<String, MediaItem>()
    private val tries = HashMap<String, Tries>()
    private val failed = ArrayList<FailedItem>()
    private var closed = false
    private var savedCount = 0
    private var skippedCount = 0
    private var doneBytes = 0L
    private var openBytes = items.sumOf { it.size }

    /** The next file; waits while another worker may still give one back. Null when there is nothing left. */
    fun take(): MediaItem? = synchronized(lock) {
        while (!closed && pending.isEmpty() && running.isNotEmpty()) lock.wait()
        if (closed || pending.isEmpty()) return null
        pending.removeFirst().also { running[it.id] = it }
    }

    fun saved(item: MediaItem, bytes: Long) = settle(item) { savedCount++; doneBytes += bytes }

    fun skipped(item: MediaItem) = settle(item) { skippedCount++; doneBytes += item.size }

    fun fail(item: MediaItem, reason: FailReason) = settle(item) { failed += FailedItem(item, reason) }

    /** The PC's hash did not match: one more try, then it counts as failed. */
    fun bad(item: MediaItem) = again(item, FailReason.DAMAGED) { it.offset = 0; ++it.bad <= 1 }

    /** The phone could not read the file to its end: one more try. */
    fun unreadable(item: MediaItem) = again(item, FailReason.UNREADABLE) { ++it.unreadable <= 1 }

    /** The PC kept [offset] bytes of an earlier try. Progress clears the count of dropped connections. */
    fun resumedAt(item: MediaItem, offset: Long) = synchronized(lock) {
        val t = tries.getOrPut(item.id) { Tries() }
        if (offset > t.offset) t.drops = 0
        t.offset = offset
    }

    /** The connection broke while this file was being sent. A file that breaks it again and again is given up. */
    fun dropped(item: MediaItem) = again(item, FailReason.CONNECTION) { ++it.drops <= MAX_DROPS }

    /** Puts a file back without counting a try (no byte of it was sent). */
    fun giveBack(item: MediaItem) = again(item, FailReason.CONNECTION) { true }

    fun close() = synchronized(lock) {
        closed = true
        lock.notifyAll()
    }

    /** Opens the queue again after [close]; files the PC no longer asks for have arrived after all. */
    fun reopen(needed: Set<String>) = synchronized(lock) {
        closed = false
        val arrived = pending.filter { it.id !in needed }
        pending.removeIf { it.id !in needed }
        for (item in arrived) {
            openBytes -= item.size
            skippedCount++
            doneBytes += item.size
        }
        lock.notifyAll()
    }

    val isDone: Boolean get() = synchronized(lock) { closed || (pending.isEmpty() && running.isEmpty()) }

    /** Sleeps up to [millis], shorter when everything is done. */
    fun awaitDone(millis: Long): Boolean {
        val end = System.nanoTime() + millis * 1_000_000
        synchronized(lock) {
            while (!(closed || (pending.isEmpty() && running.isEmpty()))) {
                val left = (end - System.nanoTime()) / 1_000_000
                if (left <= 0) return false
                lock.wait(left)
            }
            return true
        }
    }

    /** Everything that is neither on the PC nor given up, running files first. */
    fun remaining(): List<MediaItem> = synchronized(lock) { running.values.toList() + pending }

    fun totals(): Totals = synchronized(lock) {
        Totals(savedCount, skippedCount, failed.toList(), doneBytes, openBytes)
    }

    /** [openBytes] = listed size of the files that are not settled yet. */
    data class Totals(
        val saved: Int, val skipped: Int, val failed: List<FailedItem>, val doneBytes: Long, val openBytes: Long,
    )

    private fun settle(item: MediaItem, count: () -> Unit) = synchronized(lock) {
        if (running.remove(item.id) != null) {
            openBytes -= item.size
            count()
            lock.notifyAll()
        }
    }

    private fun again(item: MediaItem, reason: FailReason, allowed: (Tries) -> Boolean): Unit = synchronized(lock) {
        if (item.id !in running) return
        if (allowed(tries.getOrPut(item.id) { Tries() })) {
            running.remove(item.id)
            pending.addFirst(item)
            lock.notifyAll()
        } else {
            fail(item, reason)
        }
    }

    companion object {
        const val BIG = 50L * 1024 * 1024
        private const val MAX_DROPS = 6

        /** Big files first (largest first, so the end never hangs on one of them), the rest by date. */
        fun order(items: List<MediaItem>): List<MediaItem> {
            val (big, small) = items.partition { it.size > BIG }
            return big.sortedByDescending { it.size } + small.sortedBy { if (it.taken > 0) it.taken else it.time }
        }
    }
}
