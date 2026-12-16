package com.acarplus.nextwin.data

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.os.Build
import android.provider.Settings
import com.acarplus.nextwin.BackupService
import com.acarplus.nextwin.core.BackupClient
import com.acarplus.nextwin.core.BackupException
import com.acarplus.nextwin.core.BackupPlan
import com.acarplus.nextwin.core.FailedItem
import com.acarplus.nextwin.core.MediaItem
import com.acarplus.nextwin.core.Outcome
import com.acarplus.nextwin.core.PairingLink
import com.acarplus.nextwin.core.Progress
import com.acarplus.nextwin.core.SocketMaker
import com.acarplus.nextwin.core.Trouble
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import java.io.IOException
import java.net.Socket
import java.util.UUID

enum class ProblemKind {
    NOT_NEXTWIN, NEWER_APP_NEEDED, DAMAGED_CODE, EXPIRED_CODE, OTHER_PHONE, WRONG_PC, UNREACHABLE, LOST, STOPPED_ON_PC,
    DISK_FULL, EMPTY_GALLERY, GALLERY_ERROR, OTHER,
}

/** What the app is doing; every value is one screen. */
sealed interface Stage {
    data object Home : Stage
    data class NeedsAccess(val pc: String, val access: Access) : Stage
    data class Connecting(val pc: String) : Stage
    data class Counting(val pc: String, val found: Int) : Stage
    data class Comparing(val pc: String, val count: Int) : Stage
    data class Ready(val pc: String, val plan: BackupPlan, val noLocation: Boolean, val partial: Boolean) : Stage
    data class Sending(val pc: String, val stopping: Boolean = false) : Stage
    data class Done(
        val pc: String, val target: String, val saved: Int, val skipped: Int, val bytes: Long, val seconds: Long,
        val failed: List<FailedItem>, val cancelled: Boolean, val remaining: Int,
    ) : Stage

    data class Problem(val kind: ProblemKind, val pc: String = "", val saved: Int = 0, val canResume: Boolean = false) : Stage
}

/**
 * The one backup session of the process. It outlives the activity; the foreground service only keeps the process
 * awake while files are being sent. The pairing key exists in [link] and nowhere else.
 */
class Session(private val context: Context) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val gallery = Gallery(context)
    private val preferences = context.getSharedPreferences("nextwin", Context.MODE_PRIVATE)

    private val _stage = MutableStateFlow<Stage>(Stage.Home)
    val stage: StateFlow<Stage> = _stage.asStateFlow()
    private val _progress = MutableStateFlow(Progress())
    val progress: StateFlow<Progress> = _progress.asStateFlow()

    private var link: PairingLink? = null
    private var client: BackupClient? = null
    private var plan: BackupPlan? = null
    private var failed: List<MediaItem> = emptyList()
    private var spentMillis = 0L

    /** A code was scanned or a nextwin://pair link was opened. Ignored while files are being sent. */
    @Synchronized
    fun begin(text: String?) {
        if (_stage.value is Stage.Sending) return
        drop()
        when (val result = PairingLink.parse(text)) {
            is PairingLink.Result.Bad -> _stage.value = Stage.Problem(
                when (result.problem) {
                    PairingLink.Problem.NOT_NEXTWIN -> ProblemKind.NOT_NEXTWIN
                    PairingLink.Problem.NEWER_VERSION -> ProblemKind.NEWER_APP_NEEDED
                    PairingLink.Problem.DAMAGED -> ProblemKind.DAMAGED_CODE
                },
            )
            is PairingLink.Result.Ok -> {
                link = result.link
                gate(acceptPartial = false)
            }
        }
    }

    /** After a permission answer, or when the user comes back from the settings. */
    @Synchronized
    fun checkAccess(acceptPartial: Boolean = false) {
        if (_stage.value is Stage.NeedsAccess) gate(acceptPartial)
    }

    private fun gate(acceptPartial: Boolean) {
        val target = link ?: return
        val access = Access.of(context)
        if (access == Access.FULL || (access == Access.PARTIAL && acceptPartial)) {
            prepare(target, items = null)
        } else {
            _stage.value = Stage.NeedsAccess(target.pcName, access)
        }
    }

    private fun prepare(target: PairingLink, items: List<MediaItem>?) {
        client?.cancel()
        val mine = BackupClient(target, device(), deviceName(), gallery, routes())
        client = mine
        _progress.value = Progress()
        spentMillis = 0
        _stage.value = Stage.Connecting(target.pcName)
        scope.launch {
            try {
                val pc = mine.connect().pc
                val listed = items ?: run {
                    show(mine, Stage.Counting(pc, 0))
                    gallery.list { show(mine, Stage.Counting(pc, it)) }
                }
                if (listed.isEmpty()) {
                    mine.cancel()
                    show(mine, Stage.Problem(ProblemKind.EMPTY_GALLERY, pc))
                    return@launch
                }
                show(mine, Stage.Comparing(pc, listed.size))
                val answer = mine.plan(listed)
                synchronized(this@Session) { if (client === mine) plan = answer }
                show(
                    mine,
                    Stage.Ready(pc, answer, !Access.seesLocation(context), Access.of(context) != Access.FULL),
                )
            } catch (e: BackupException) {
                mine.cancel()
                show(mine, Stage.Problem(kind(e.trouble), target.pcName))
            } catch (_: Exception) {
                // MediaStore can throw nearly anything when a card is pulled out or a permission is taken away.
                mine.cancel()
                show(mine, Stage.Problem(ProblemKind.GALLERY_ERROR, target.pcName))
            }
        }
    }

    /** "Back up" was pressed: the only place where sending starts. */
    @Synchronized
    fun start() {
        val ready = _stage.value as? Stage.Ready ?: return
        val mine = client ?: return
        val agreed = plan ?: return
        send(mine, ready.pc) { mine.transfer(agreed) }
    }

    /** Goes on after a lost connection with the files that are left. */
    @Synchronized
    fun reconnect() {
        val problem = _stage.value as? Stage.Problem ?: return
        val mine = client ?: return
        if (problem.canResume) send(mine, problem.pc) { mine.resume() }
    }

    /** Offers the failed files again; the user confirms on the plan screen. */
    @Synchronized
    fun retryFailed() {
        val target = link ?: return
        if (failed.isNotEmpty()) prepare(target, failed)
    }

    private fun send(mine: BackupClient, pc: String, work: () -> Outcome) {
        _stage.value = Stage.Sending(pc)
        BackupService.start(context)
        val begun = System.nanoTime()
        val ticker = scope.launch {
            while (true) {
                _progress.value = mine.progress()
                delay(200)
            }
        }
        scope.launch {
            val outcome = try {
                work()
            } finally {
                ticker.cancel()
            }
            synchronized(this@Session) {
                if (client !== mine) return@launch
                spentMillis += (System.nanoTime() - begun) / 1_000_000
                failed = outcome.failed.map { it.item }
                val done = outcome.saved + outcome.skipped
                _progress.value = mine.progress().copy(speed = 0)
                _stage.value = when (outcome.trouble) {
                    null, Trouble.CANCELLED -> Stage.Done(
                        pc, plan?.target.orEmpty(), outcome.saved, outcome.skipped, outcome.bytes, spentMillis / 1000,
                        outcome.failed, outcome.trouble != null, outcome.remaining,
                    )
                    Trouble.LOST, Trouble.UNREACHABLE, Trouble.BUSY, Trouble.PROTOCOL, Trouble.WRONG_PC ->
                        Stage.Problem(ProblemKind.LOST, pc, done, canResume = true)
                    else -> Stage.Problem(kind(outcome.trouble), pc, done)
                }
            }
        }
    }

    @Synchronized
    fun stop() {
        val sending = _stage.value as? Stage.Sending ?: return
        _stage.value = sending.copy(stopping = true)
        val mine = client
        scope.launch { mine?.cancel() }
    }

    /** Android ended the foreground service (its daily time is used up): keep the rest for "Reconnect". */
    @Synchronized
    fun pause() {
        val mine = client
        if (_stage.value is Stage.Sending) scope.launch { mine?.interrupt() }
    }

    @Synchronized
    fun home() {
        if (_stage.value is Stage.Sending) return
        drop()
        _stage.value = Stage.Home
    }

    private fun drop() {
        val old = client
        client = null
        plan = null
        link = null
        failed = emptyList()
        if (old != null) scope.launch { old.cancel() }
    }

    @Synchronized
    private fun show(mine: BackupClient, next: Stage) {
        if (client === mine) _stage.value = next
    }

    private fun kind(trouble: Trouble): ProblemKind = when (trouble) {
        Trouble.WRONG_CODE -> ProblemKind.EXPIRED_CODE
        Trouble.OTHER_DEVICE -> ProblemKind.OTHER_PHONE
        Trouble.VERSION -> ProblemKind.NEWER_APP_NEEDED
        Trouble.WRONG_PC -> ProblemKind.WRONG_PC
        Trouble.UNREACHABLE -> ProblemKind.UNREACHABLE
        Trouble.LOST -> ProblemKind.LOST
        Trouble.STOPPED_ON_PC -> ProblemKind.STOPPED_ON_PC
        Trouble.DISK_FULL -> ProblemKind.DISK_FULL
        Trouble.BUSY, Trouble.PROTOCOL, Trouble.CANCELLED -> ProblemKind.OTHER
    }

    private fun device(): String = preferences.getString("device", null)
        ?: UUID.randomUUID().toString().also { preferences.edit().putString("device", it).apply() }

    private fun deviceName(): String =
        (Settings.Global.getString(context.contentResolver, "device_name") ?: Build.MODEL).trim().take(64).ifEmpty { "Android" }

    // ---- network: the local one, even when mobile data is the phone's default ----

    private val networks = context.getSystemService(ConnectivityManager::class.java)

    @Suppress("DEPRECATION")
    private fun localNetwork(): Network? = networks.allNetworks.firstOrNull(::isLocal)

    private fun isLocal(network: Network): Boolean = networks.getNetworkCapabilities(network)?.let {
        (it.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) || it.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)) &&
            !it.hasTransport(NetworkCapabilities.TRANSPORT_VPN)
    } == true

    /** Looked up for every socket: after a Wi-Fi drop the network is a new object. */
    private fun routes(): List<SocketMaker> = listOf(
        SocketMaker { localNetwork()?.socketFactory?.createSocket() ?: throw IOException("no Wi-Fi") },
        SocketMaker {
            val default = networks.activeNetwork
            if (default != null && isLocal(default)) throw IOException("already tried")
            Socket()
        },
    )
}
