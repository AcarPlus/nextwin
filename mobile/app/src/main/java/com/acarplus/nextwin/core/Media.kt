package com.acarplus.nextwin.core

import java.io.Closeable
import java.io.IOException
import java.io.InputStream

/** One photo or video of the gallery. Times are Unix milliseconds; taken 0 = unknown. */
data class MediaItem(
    val id: String,
    val path: String,
    val size: Long,
    val time: Long,
    val taken: Long,
    val isVideo: Boolean,
    val volume: String = "",
) {
    val name: String get() = path.substringAfterLast('/')
}

class OpenMedia(val length: Long, val stream: InputStream) : Closeable {
    override fun close() = stream.close()
}

/** Opens the original bytes of an item. The only thing the transfer code needs from Android. */
fun interface MediaSource {
    @Throws(IOException::class)
    fun open(item: MediaItem): OpenMedia
}

data class KindCount(val count: Int, val bytes: Long)

/** The PC's answer to the list: what it wants and what it already has. */
data class BackupPlan(
    val need: List<MediaItem>,
    val have: Int,
    val free: Long,
    val target: String,
) {
    val bytes: Long = need.sumOf { it.size }
    val photos: KindCount = need.filter { !it.isVideo }.let { l -> KindCount(l.size, l.sumOf { it.size }) }
    val videos: KindCount = need.filter { it.isVideo }.let { l -> KindCount(l.size, l.sumOf { it.size }) }
    val fits: Boolean get() = free <= 0 || bytes <= free

    companion object {
        /** Unknown and repeated ids are dropped: only listed files can ever be sent. */
        fun of(listed: List<MediaItem>, needIds: List<String>, have: Int, free: Long, target: String): BackupPlan {
            val byId = listed.associateBy { it.id }
            return BackupPlan(needIds.distinct().mapNotNull { byId[it] }, have, free, target)
        }
    }
}
