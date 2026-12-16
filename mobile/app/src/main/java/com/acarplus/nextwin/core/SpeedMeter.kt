package com.acarplus.nextwin.core

/** Average speed over the last few seconds, fed with a growing byte counter. Not thread-safe. */
class SpeedMeter(private val windowMillis: Long = 8_000) {
    private val samples = ArrayDeque<Pair<Long, Long>>()

    /** Bytes per second. */
    fun update(nowMillis: Long, bytes: Long): Long {
        samples.addLast(nowMillis to bytes)
        while (samples.size > 2 && samples[1].first <= nowMillis - windowMillis) samples.removeFirst()
        val (firstTime, firstBytes) = samples.first()
        val span = nowMillis - firstTime
        return if (span < 400) 0 else (bytes - firstBytes) * 1000 / span
    }

    companion object {
        /** Seconds left, or -1 while it cannot be told. */
        fun secondsLeft(bytesLeft: Long, speed: Long): Long = when {
            bytesLeft <= 0 -> 0
            speed < 10_000 -> -1
            else -> (bytesLeft + speed - 1) / speed
        }
    }
}
