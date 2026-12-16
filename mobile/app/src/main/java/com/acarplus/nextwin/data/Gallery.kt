package com.acarplus.nextwin.data

import android.content.ContentUris
import android.content.Context
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.MediaStore
import android.provider.MediaStore.MediaColumns
import com.acarplus.nextwin.core.MediaItem
import com.acarplus.nextwin.core.MediaSource
import com.acarplus.nextwin.core.OpenMedia
import java.io.FileNotFoundException
import java.util.Locale

/** Reads the gallery through MediaStore. Only ever reads. */
class Gallery(private val context: Context) : MediaSource {
    private val resolver = context.contentResolver

    /** Every photo and video of every volume, SD cards included. [found] is told the count now and then. */
    fun list(found: (Int) -> Unit): List<MediaItem> {
        val items = ArrayList<MediaItem>()
        for (volume in volumes()) {
            read(volume, video = false, items, found)
            read(volume, video = true, items, found)
        }
        found(items.size)
        return separate(items)
    }

    private fun volumes(): List<String> = if (Build.VERSION.SDK_INT >= 29) {
        MediaStore.getExternalVolumeNames(context).sortedByDescending { it == MediaStore.VOLUME_EXTERNAL_PRIMARY }
    } else {
        listOf("external")
    }

    private fun collection(volume: String, video: Boolean): Uri =
        if (video) MediaStore.Video.Media.getContentUri(volume) else MediaStore.Images.Media.getContentUri(volume)

    @Suppress("DEPRECATION")
    private fun read(volume: String, video: Boolean, into: MutableList<MediaItem>, found: (Int) -> Unit) {
        val modern = Build.VERSION.SDK_INT >= 29
        val taken = "datetaken"
        val columns = arrayOf(
            MediaColumns._ID, MediaColumns.DISPLAY_NAME, MediaColumns.SIZE, MediaColumns.DATE_MODIFIED, taken,
            if (modern) MediaColumns.RELATIVE_PATH else MediaColumns.DATA,
        )
        val visible = when {
            Build.VERSION.SDK_INT >= 30 -> "${MediaColumns.IS_PENDING}=0 AND ${MediaColumns.IS_TRASHED}=0 AND "
            modern -> "${MediaColumns.IS_PENDING}=0 AND "
            else -> ""
        } + "${MediaColumns.SIZE}>0"
        resolver.query(collection(volume, video), columns, visible, null, null)?.use { row ->
            while (row.moveToNext()) {
                val name = row.getString(1)
                val place = row.getString(5).orEmpty()
                val path = if (modern) name?.let { place.trim('/') + "/" + it }?.trimStart('/') else withoutRoot(place)
                if (path.isNullOrEmpty()) continue
                into += MediaItem(
                    id = (if (video) "v" else "i") + row.getLong(0),
                    path = path,
                    size = row.getLong(2),
                    time = row.getLong(3) * 1000,
                    taken = maxOf(0, row.getLong(4)),
                    isVideo = video,
                    volume = volume,
                )
                if (into.size % 250 == 0) found(into.size)
            }
        }
    }

    override fun open(item: MediaItem): OpenMedia {
        val plain = ContentUris.withAppendedId(collection(item.volume, item.isVideo), item.id.drop(1).toLong())
        if (Build.VERSION.SDK_INT >= 29) {
            // The original, with the GPS position. Refused (in several ways) when the permission is missing.
            try {
                return open(MediaStore.setRequireOriginal(plain), item)
            } catch (_: Exception) {
            }
        }
        return open(plain, item)
    }

    private fun open(uri: Uri, item: MediaItem): OpenMedia {
        val file = if (Build.VERSION.SDK_INT >= 31) {
            // Never let Android convert a HEVC video for us: the PC gets the bytes as they are.
            val options = Bundle().apply { putBoolean(MediaStore.EXTRA_ACCEPT_ORIGINAL_MEDIA_FORMAT, true) }
            resolver.openTypedAssetFileDescriptor(uri, if (item.isVideo) "video/*" else "image/*", options)
        } else {
            resolver.openAssetFileDescriptor(uri, "r")
        } ?: throw FileNotFoundException(item.id)
        val length = file.length.takeIf { it >= 0 } ?: file.parcelFileDescriptor.statSize.takeIf { it >= 0 } ?: item.size
        return try {
            OpenMedia(length, file.createInputStream())
        } catch (e: Exception) {
            file.close()
            throw e
        }
    }

    companion object {
        private val ROOT = Regex("^/(storage/emulated/\\d+|storage/[^/]+|sdcard|mnt/[^/]+)/")

        internal fun withoutRoot(path: String): String = path.replace(ROOT, "").trimStart('/')

        /** The same folder and name can exist on the phone and on the SD card; the card's copy gets its own folder. */
        internal fun separate(items: List<MediaItem>): List<MediaItem> {
            val seen = HashSet<String>(items.size * 2)
            return items.map { item ->
                if (seen.add(item.path.lowercase(Locale.ROOT))) item
                else item.copy(path = "SD/" + item.path).also { seen.add(it.path.lowercase(Locale.ROOT)) }
            }
        }
    }
}
