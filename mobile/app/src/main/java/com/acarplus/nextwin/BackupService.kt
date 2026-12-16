package com.acarplus.nextwin

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.wifi.WifiManager
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import com.acarplus.nextwin.core.Format
import com.acarplus.nextwin.core.Progress
import com.acarplus.nextwin.data.Session
import com.acarplus.nextwin.data.Stage
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch

/** Keeps the phone awake and shows the progress while [Session] sends files. Does no work itself. */
class BackupService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private val session: Session get() = (application as App).session
    private var wakeLock: PowerManager.WakeLock? = null
    private val wifiLocks = ArrayList<WifiManager.WifiLock>()
    private var watching = false

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            session.stop()
            if (!watching) stopSelf()
            return START_NOT_STICKY
        }
        channels()
        try {
            ServiceCompat.startForeground(
                this, PROGRESS_ID, progressNotification(session.progress.value),
                if (Build.VERSION.SDK_INT >= 29) ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC else 0,
            )
        } catch (_: IllegalStateException) {
            // Not allowed right now (daily limit used up): the backup goes on while the app is open.
            stopSelf()
            return START_NOT_STICKY
        }
        if (!watching) {
            watching = true
            lock()
            scope.launch {
                while (session.stage.value is Stage.Sending) {
                    manager().notify(PROGRESS_ID, progressNotification(session.progress.value))
                    delay(1000)
                }
                val end = session.stage.first { it !is Stage.Sending }
                ServiceCompat.stopForeground(this@BackupService, ServiceCompat.STOP_FOREGROUND_REMOVE)
                if (!MainActivity.visible) endNotification(end)?.let { manager().notify(END_ID, it) }
                stopSelf()
            }
        }
        return START_NOT_STICKY
    }

    override fun onTimeout(startId: Int, fgsType: Int) {
        session.pause()
        stopSelf()
    }

    override fun onDestroy() {
        scope.cancel()
        wakeLock?.takeIf { it.isHeld }?.release()
        wifiLocks.forEach { if (it.isHeld) it.release() }
        super.onDestroy()
    }

    @Suppress("DEPRECATION")
    private fun lock() {
        wakeLock = getSystemService(PowerManager::class.java)
            .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "nextwin:backup")
            .apply { setReferenceCounted(false); acquire(6 * 60 * 60 * 1000L) }
        val wifi = applicationContext.getSystemService(WifiManager::class.java)
        // Low latency only counts while the screen is on; high performance covers the rest on older versions.
        val modes = listOfNotNull(
            WifiManager.WIFI_MODE_FULL_HIGH_PERF,
            if (Build.VERSION.SDK_INT >= 29) WifiManager.WIFI_MODE_FULL_LOW_LATENCY else null,
        )
        for (mode in modes) {
            wifiLocks += wifi.createWifiLock(mode, "nextwin:backup$mode").apply { setReferenceCounted(false); acquire() }
        }
    }

    private fun manager() = getSystemService(NotificationManager::class.java)

    private fun channels() {
        manager().createNotificationChannel(
            NotificationChannel(PROGRESS, getString(R.string.channel_progress), NotificationManager.IMPORTANCE_LOW),
        )
        manager().createNotificationChannel(
            NotificationChannel(END, getString(R.string.channel_end), NotificationManager.IMPORTANCE_DEFAULT),
        )
    }

    private fun base(channel: String) = NotificationCompat.Builder(this, channel)
        .setSmallIcon(R.drawable.ic_notification)
        .setColor(0xFF7A5CFF.toInt())
        .setContentIntent(
            PendingIntent.getActivity(
                this, 0,
                Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
                PendingIntent.FLAG_IMMUTABLE,
            ),
        )

    private fun progressNotification(progress: Progress): android.app.Notification {
        val format = Format(resources.configuration.locales[0])
        val stop = PendingIntent.getService(
            this, 1, Intent(this, BackupService::class.java).setAction(ACTION_STOP), PendingIntent.FLAG_IMMUTABLE,
        )
        return base(PROGRESS)
            .setContentTitle(getString(R.string.notify_title, (progress.fraction * 100).toInt()))
            .setContentText(
                if (progress.reconnecting) getString(R.string.sending_reconnecting)
                else getString(R.string.of_sizes, format.bytes(progress.doneBytes), format.bytes(progress.totalBytes)),
            )
            .setProgress(1000, (progress.fraction * 1000).toInt(), progress.totalBytes == 0L)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setCategory(NotificationCompat.CATEGORY_PROGRESS)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
            .addAction(0, getString(R.string.stop), stop)
            .build()
    }

    private fun endNotification(stage: Stage): android.app.Notification? {
        val format = Format(resources.configuration.locales[0])
        val (title, text) = when (stage) {
            is Stage.Done -> if (stage.cancelled) return null else
                getString(R.string.notify_done) to
                    resources.getQuantityString(R.plurals.files, stage.saved, format.count(stage.saved))
            is Stage.Problem -> getString(R.string.notify_problem) to getString(R.string.notify_problem_text)
            else -> return null
        }
        return base(END).setContentTitle(title).setContentText(text).setAutoCancel(true).build()
    }

    companion object {
        private const val PROGRESS = "progress"
        private const val END = "end"
        private const val PROGRESS_ID = 1
        private const val END_ID = 2
        private const val ACTION_STOP = "com.acarplus.nextwin.STOP"

        fun start(context: Context) {
            try {
                ContextCompat.startForegroundService(context, Intent(context, BackupService::class.java))
            } catch (_: IllegalStateException) {
                // Started from the background: the backup still runs as long as the app lives.
            }
        }
    }
}
