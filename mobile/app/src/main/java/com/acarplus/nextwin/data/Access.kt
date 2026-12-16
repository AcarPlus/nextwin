package com.acarplus.nextwin.data

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.content.ContextCompat

/** Which part of the gallery Android lets the app see. */
enum class Access {
    NONE, PARTIAL, FULL;

    companion object {
        private fun Context.has(permission: String) =
            ContextCompat.checkSelfPermission(this, permission) == PackageManager.PERMISSION_GRANTED

        fun of(context: Context): Access = when {
            Build.VERSION.SDK_INT < 33 ->
                if (context.has(Manifest.permission.READ_EXTERNAL_STORAGE)) FULL else NONE
            context.has(Manifest.permission.READ_MEDIA_IMAGES) && context.has(Manifest.permission.READ_MEDIA_VIDEO) -> FULL
            context.has(Manifest.permission.READ_MEDIA_IMAGES) || context.has(Manifest.permission.READ_MEDIA_VIDEO) -> PARTIAL
            Build.VERSION.SDK_INT >= 34 && context.has(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED) -> PARTIAL
            else -> NONE
        }

        /** Without it Android cuts the GPS position out of the photos it hands over. */
        fun seesLocation(context: Context): Boolean =
            Build.VERSION.SDK_INT < 29 || context.has(Manifest.permission.ACCESS_MEDIA_LOCATION)

        fun wanted(): Array<String> = buildList {
            if (Build.VERSION.SDK_INT >= 33) {
                add(Manifest.permission.READ_MEDIA_IMAGES)
                add(Manifest.permission.READ_MEDIA_VIDEO)
            } else {
                add(Manifest.permission.READ_EXTERNAL_STORAGE)
            }
            if (Build.VERSION.SDK_INT >= 34) add(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED)
            if (Build.VERSION.SDK_INT >= 29) add(Manifest.permission.ACCESS_MEDIA_LOCATION)
        }.toTypedArray()
    }
}
