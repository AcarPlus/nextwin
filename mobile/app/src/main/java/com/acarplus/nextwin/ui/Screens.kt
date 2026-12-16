package com.acarplus.nextwin.ui

import android.Manifest
import android.os.Build
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.annotation.DrawableRes
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.acarplus.nextwin.R
import com.acarplus.nextwin.core.FailReason
import com.acarplus.nextwin.core.KindCount
import com.acarplus.nextwin.data.Access
import com.acarplus.nextwin.data.ProblemKind
import com.acarplus.nextwin.data.Session
import com.acarplus.nextwin.data.Stage

@Composable
fun NextwinApp(session: Session, scanning: MutableState<Boolean>) {
    val stage by session.stage.collectAsStateWithLifecycle()
    var scan by scanning
    val toScanner = {
        session.home()
        scan = true
    }
    // While sending, Back leaves the app and the backup goes on.
    BackHandler(enabled = scan || (stage != Stage.Home && stage !is Stage.Sending)) {
        if (scan) scan = false else session.home()
    }
    Box(Modifier.fillMaxSize()) {
        AuroraBackground()
        AnimatedContent(
            targetState = if (scan) null else stage,
            contentKey = { it?.let { s -> s::class } },
            transitionSpec = {
                fadeIn(tween(320, 120)) togetherWith (fadeOut(tween(220)) + scaleOut(tween(220), 0.97f))
            },
            label = "screen",
        ) { shown ->
            when (shown) {
                null -> ScannerScreen({ scan = false; session.begin(it) }, { scan = false })
                Stage.Home -> HomeScreen { scan = true }
                is Stage.NeedsAccess -> AccessScreen(shown, session)
                is Stage.Connecting, is Stage.Counting, is Stage.Comparing -> Unit
                is Stage.Ready -> PlanScreen(shown, session)
                is Stage.Sending -> SendingScreen(shown, session)
                is Stage.Done -> DoneScreen(shown, session)
                is Stage.Problem -> ProblemScreen(shown, session, toScanner)
            }
        }
        // The three short steps share one screen, so that the ring keeps turning between them.
        val busy = !scan && (stage is Stage.Connecting || stage is Stage.Counting || stage is Stage.Comparing)
        AnimatedContent(busy, transitionSpec = { fadeIn(tween(320)) togetherWith fadeOut(tween(220)) }, label = "busy") {
            if (it) BusyScreen(stage, session::home)
        }
    }
}

// ---- building blocks ----

@Composable
fun ScreenFrame(
    bottom: @Composable ColumnScope.() -> Unit = {},
    onBack: (() -> Unit)? = null,
    top: (@Composable () -> Unit)? = null,
    content: @Composable ColumnScope.() -> Unit,
) {
    Box(Modifier.fillMaxSize().safeDrawingPadding(), Alignment.TopCenter) {
        Column(Modifier.widthIn(max = 560.dp).fillMaxSize().padding(horizontal = 22.dp)) {
            if (onBack != null) {
                RoundButton(R.drawable.ic_back, stringResource(R.string.back), onBack, Modifier.padding(top = 10.dp))
            }
            if (top != null) Box(Modifier.padding(top = 20.dp)) { top() }
            Column(
                Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState()).padding(vertical = 20.dp),
                Arrangement.spacedBy(16.dp, Alignment.CenterVertically), Alignment.CenterHorizontally, content,
            )
            Column(Modifier.fillMaxWidth().padding(top = 6.dp, bottom = 18.dp), Arrangement.spacedBy(12.dp), content = bottom)
        }
    }
}

@Composable
fun BigIcon(@DrawableRes icon: Int, color: Color = LocalAurora.current.accent) {
    Box(
        Modifier.appear().size(112.dp)
            .background(Brush.radialGradient(listOf(color.copy(alpha = 0.34f), Color.Transparent)), CircleShape),
        Alignment.Center,
    ) { Icon(painterResource(icon), null, Modifier.size(56.dp), color) }
}

@Composable
fun Headline(title: String, text: String?, order: Int = 1) {
    val colors = LocalAurora.current
    Text(
        title, Modifier.appear(order).fillMaxWidth().semantics { heading(); liveRegion = LiveRegionMode.Polite },
        colors.text, style = Type.title, textAlign = TextAlign.Center,
    )
    if (text != null) {
        Text(text, Modifier.appear(order + 1).fillMaxWidth(), colors.dim, style = Type.body, textAlign = TextAlign.Center)
    }
}

@Composable
private fun Line(@DrawableRes icon: Int, label: String, value: String) {
    val colors = LocalAurora.current
    Row(
        Modifier.fillMaxWidth().padding(vertical = 7.dp).semantics(mergeDescendants = true) {},
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(painterResource(icon), null, Modifier.size(20.dp), colors.accent)
        Text(label, Modifier.padding(horizontal = 12.dp), colors.dim, style = Type.body)
        Text(value, Modifier.weight(1f), colors.text, style = Type.strong, textAlign = TextAlign.End)
    }
}

@Composable
private fun Notice(text: String, action: String? = null, onAction: () -> Unit = {}) {
    val colors = LocalAurora.current
    GlassCard(padding = 14.dp) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Icon(painterResource(R.drawable.ic_warn), null, Modifier.size(22.dp), colors.warn)
            Text(text, Modifier.weight(1f).padding(horizontal = 12.dp), colors.text, style = Type.small)
            if (action != null) TextButton(onAction) { Text(action, color = colors.accent, style = Type.strong) }
        }
    }
}

@Composable
private fun stages() = listOf(
    stringResource(R.string.stage_connect), stringResource(R.string.stage_gallery),
    stringResource(R.string.stage_check), stringResource(R.string.stage_send),
)

@Composable
private fun duration(seconds: Long): String = when {
    seconds < 0 -> stringResource(R.string.time_unknown)
    seconds < 60 -> stringResource(R.string.time_seconds, seconds.toInt())
    seconds < 3600 -> stringResource(R.string.time_minutes, ((seconds + 30) / 60).toInt())
    else -> stringResource(R.string.time_hours, (seconds / 3600).toInt(), (seconds % 3600 / 60).toInt())
}

// ---- screens ----

@Composable
private fun HomeScreen(onScan: () -> Unit) {
    val colors = LocalAurora.current
    ScreenFrame(bottom = { Box(Modifier.appear(6)) { GlowButton(stringResource(R.string.scan), onScan, icon = R.drawable.ic_qr) } }) {
        AuroraRing(1f, Modifier.appear().size(148.dp)) {
            Row(Modifier, Arrangement.spacedBy(6.dp), Alignment.CenterVertically) {
                Icon(painterResource(R.drawable.ic_photo), null, Modifier.size(30.dp), colors.text)
                Icon(painterResource(R.drawable.ic_monitor), null, Modifier.size(30.dp), colors.text)
            }
        }
        Headline(stringResource(R.string.home_title), stringResource(R.string.home_text))
        Spacer(Modifier.height(2.dp))
        listOf(
            R.string.step1_title to R.string.step1_text,
            R.string.step2_title to R.string.step2_text,
            R.string.step3_title to R.string.step3_text,
        ).forEachIndexed { index, (title, text) ->
            GlassCard(Modifier.appear(3 + index), padding = 14.dp) {
                Row(Modifier.semantics(mergeDescendants = true) {}, verticalAlignment = Alignment.CenterVertically) {
                    Box(
                        Modifier.size(38.dp).clip(CircleShape).background(Brush.linearGradient(listOf(Color(0xFF4F46E5), Color(0xFF9A46C8)))),
                        Alignment.Center,
                    ) { Text("${index + 1}", color = Color.White, style = Type.strong) }
                    Column(Modifier.padding(start = 14.dp)) {
                        Text(stringResource(title), color = colors.text, style = Type.strong)
                        Text(stringResource(text), color = colors.dim, style = Type.small)
                    }
                }
            }
        }
    }
}

@Composable
private fun AccessScreen(stage: Stage.NeedsAccess, session: Session) {
    val context = LocalContext.current
    var asked by rememberSaveable { mutableStateOf(false) }
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        asked = true
        session.checkAccess()
    }
    LifecycleResumeEffect(Unit) {
        session.checkAccess()
        onPauseOrDispose { }
    }
    val partial = stage.access == Access.PARTIAL
    ScreenFrame(
        onBack = session::home,
        bottom = {
            GlowButton(stringResource(if (partial) R.string.partial_full else R.string.access_allow), { ask.launch(Access.wanted()) })
            if (asked) GhostButton(stringResource(R.string.open_settings), { openAppSettings(context) })
            if (partial) GhostButton(stringResource(R.string.partial_go), { session.checkAccess(acceptPartial = true) })
        },
    ) {
        BigIcon(R.drawable.ic_photo)
        Headline(
            stringResource(if (partial) R.string.partial_title else R.string.access_title),
            stringResource(if (partial) R.string.partial_text else R.string.access_text),
        )
        if (asked) Notice(stringResource(R.string.access_hint_settings))
    }
}

@Composable
private fun BusyScreen(stage: Stage, onCancel: () -> Unit) {
    val colors = LocalAurora.current
    // Keeps the last text while the screen fades out.
    var shown by remember { mutableStateOf(stage) }
    if (stage is Stage.Connecting || stage is Stage.Counting || stage is Stage.Comparing) shown = stage
    val now = shown
    val (title, text, active) = when (now) {
        is Stage.Counting -> Triple(stringResource(R.string.counting_title), stringResource(R.string.counting_text), 1)
        is Stage.Comparing -> Triple(stringResource(R.string.comparing_title, now.pc), stringResource(R.string.comparing_text), 2)
        else -> Triple(
            stringResource(R.string.connecting_title, (now as? Stage.Connecting)?.pc.orEmpty()),
            stringResource(R.string.connecting_text), 0,
        )
    }
    ScreenFrame(
        top = { StageBar(stages(), active) },
        bottom = { GhostButton(stringResource(R.string.cancel), onCancel) },
    ) {
        val format = LocalFormat.current
        AuroraRing(null, Modifier.appear().widthIn(max = 280.dp).fillMaxWidth(0.72f)) {
            when (now) {
                is Stage.Counting -> CountUp(now.found.toLong(), Type.hero.copy(fontSize = Type.title.fontSize * 1.6f)) { format.count(it) }
                is Stage.Comparing -> CountUp(now.count.toLong(), Type.hero.copy(fontSize = Type.title.fontSize * 1.6f)) { format.count(it) }
                else -> Icon(painterResource(R.drawable.ic_monitor), null, Modifier.size(56.dp), colors.text)
            }
        }
        Headline(title, text)
    }
}

@Composable
private fun PlanScreen(stage: Stage.Ready, session: Session) {
    val colors = LocalAurora.current
    val format = LocalFormat.current
    val context = LocalContext.current
    val plan = stage.plan
    val nothing = plan.need.isEmpty()
    val notify = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { session.start() }
    var noLocation by remember { mutableStateOf(stage.noLocation) }
    val location = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {
        if (it) noLocation = false else openAppSettings(context)
    }
    LifecycleResumeEffect(Unit) {
        noLocation = !Access.seesLocation(context)
        onPauseOrDispose { }
    }
    ScreenFrame(
        top = { StageBar(stages(), 2) },
        bottom = {
            if (nothing) {
                GlowButton(stringResource(R.string.done_home), session::home)
            } else {
                GlowButton(stringResource(R.string.plan_start), {
                    if (Build.VERSION.SDK_INT >= 33) notify.launch(Manifest.permission.POST_NOTIFICATIONS) else session.start()
                })
                GhostButton(stringResource(R.string.cancel), session::home)
            }
        },
    ) {
        if (nothing) {
            AuroraRing(1f, Modifier.appear().size(190.dp)) { DrawnCheck(Modifier.size(86.dp)) }
            Headline(stringResource(R.string.plan_nothing_title), stringResource(R.string.plan_nothing_text, stage.pc))
        } else {
            Column(
                Modifier.appear().semantics(mergeDescendants = true) { heading() }, horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Row(verticalAlignment = Alignment.Bottom) {
                    CountUp(plan.need.size.toLong(), Type.hero) { format.count(it) }
                    Text(stringResource(R.string.plan_new), Modifier.padding(start = 10.dp, bottom = 11.dp), colors.dim, style = Type.title)
                }
                CountUp(plan.bytes, Type.title, color = colors.accent) { format.bytes(it) }
            }
            GlassCard(Modifier.appear(1)) {
                SplitBar(plan.photos, plan.videos)
                Row(Modifier.padding(top = 14.dp), Arrangement.spacedBy(12.dp)) {
                    Kind(R.drawable.ic_photo, stringResource(R.string.plan_photos), plan.photos, Teal, Modifier.weight(1f))
                    Kind(R.drawable.ic_video, stringResource(R.string.plan_videos), plan.videos, Pink, Modifier.weight(1f))
                }
            }
        }
        GlassCard(Modifier.appear(2)) {
            Line(R.drawable.ic_check, stringResource(R.string.plan_have), format.count(plan.have))
            if (plan.target.isNotEmpty()) Line(R.drawable.ic_folder, stringResource(R.string.plan_target), plan.target)
            if (plan.free > 0) Line(R.drawable.ic_disk, stringResource(R.string.plan_free), format.bytes(plan.free))
        }
        if (!nothing && !plan.fits) Notice(stringResource(R.string.plan_warn_space))
        if (!nothing && noLocation) {
            Notice(stringResource(R.string.plan_warn_location), stringResource(R.string.fix)) {
                if (Build.VERSION.SDK_INT >= 29) location.launch(Manifest.permission.ACCESS_MEDIA_LOCATION)
            }
        }
        if (stage.partial) Notice(stringResource(R.string.plan_warn_partial))
    }
}

/** How the bytes divide between photos and videos. */
@Composable
private fun SplitBar(photos: KindCount, videos: KindCount) {
    val all = (photos.bytes + videos.bytes).coerceAtLeast(1)
    val part = (photos.bytes.toFloat() / all).coerceIn(0.02f, 0.98f)
    Row(Modifier.fillMaxWidth().height(10.dp), Arrangement.spacedBy(3.dp)) {
        if (photos.count > 0) Box(Modifier.weight(part).fillMaxSize().clip(CircleShape).background(Brush.horizontalGradient(listOf(Teal, Violet))))
        if (videos.count > 0) Box(Modifier.weight(1 - part).fillMaxSize().clip(CircleShape).background(Brush.horizontalGradient(listOf(Violet, Pink))))
    }
}

@Composable
private fun Kind(@DrawableRes icon: Int, label: String, kind: KindCount, tint: Color, modifier: Modifier) {
    val colors = LocalAurora.current
    val format = LocalFormat.current
    Column(modifier.semantics(mergeDescendants = true) {}) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Icon(painterResource(icon), null, Modifier.size(18.dp), if (colors.dark) tint else colors.accent)
            Text(label, Modifier.padding(start = 8.dp), colors.dim, style = Type.small)
        }
        CountUp(kind.count.toLong(), Type.number, Modifier.padding(top = 2.dp)) { format.count(it) }
        Text(format.bytes(kind.bytes), color = colors.dim, style = Type.small)
    }
}

@Composable
private fun SendingScreen(stage: Stage.Sending, session: Session) {
    val colors = LocalAurora.current
    val format = LocalFormat.current
    val progress by session.progress.collectAsStateWithLifecycle()
    var confirm by rememberSaveable { mutableStateOf(false) }
    val percent = (progress.fraction * 100).toInt()
    ScreenFrame(
        top = { StageBar(stages(), 3) },
        bottom = {
            GhostButton(
                stringResource(if (stage.stopping) R.string.sending_stopping else R.string.stop), { confirm = true },
                enabled = !stage.stopping,
            )
        },
    ) {
        val spoken = stringResource(R.string.percent_done, percent)
        AuroraRing(
            progress.fraction,
            Modifier.appear().widthIn(max = 320.dp).fillMaxWidth(0.82f).semantics(mergeDescendants = true) {
                contentDescription = spoken
                progressBarRangeInfo = ProgressBarRangeInfo(progress.fraction, 0f..1f)
            },
        ) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Row(verticalAlignment = Alignment.Bottom) {
                    CountUp(percent.toLong(), Type.hero.copy(fontSize = Type.hero.fontSize * 1.15f)) { "$it" }
                    Text("%", Modifier.padding(start = 3.dp, bottom = 12.dp), colors.dim, style = Type.title)
                }
                Text(
                    stringResource(R.string.of_sizes, format.bytes(progress.doneBytes), format.bytes(progress.totalBytes)),
                    color = colors.dim, style = Type.body,
                )
            }
        }
        Headline(stringResource(R.string.sending_title, stage.pc), stringResource(R.string.sending_text))
        GlassCard(Modifier.appear(3)) {
            Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp)) {
                Fact(
                    stringResource(R.string.sending_speed),
                    if (progress.speed > 0) stringResource(R.string.per_second, format.bytes(progress.speed)) else stringResource(R.string.time_unknown),
                    Modifier.weight(1f),
                )
                Fact(stringResource(R.string.sending_left), duration(progress.secondsLeft), Modifier.weight(1f))
                Fact(
                    stringResource(R.string.sending_files),
                    stringResource(R.string.of_files, format.count(progress.doneFiles), format.count(progress.totalFiles)),
                    Modifier.weight(1f),
                )
            }
            Text(
                if (progress.reconnecting) stringResource(R.string.sending_reconnecting) else progress.current,
                Modifier.padding(top = 12.dp).fillMaxWidth(), if (progress.reconnecting) colors.warn else colors.dim,
                style = Type.small, maxLines = 1, overflow = TextOverflow.MiddleEllipsis, textAlign = TextAlign.Center, minLines = 1,
            )
        }
    }
    if (confirm && !stage.stopping) {
        AlertDialog(
            onDismissRequest = { confirm = false },
            title = { Text(stringResource(R.string.stop_question)) },
            text = { Text(stringResource(R.string.stop_text)) },
            confirmButton = { TextButton({ confirm = false; session.stop() }) { Text(stringResource(R.string.stop), color = colors.bad) } },
            dismissButton = { TextButton({ confirm = false }) { Text(stringResource(R.string.stop_keep)) } },
        )
    }
}

@Composable
private fun Fact(label: String, value: String, modifier: Modifier = Modifier) {
    val colors = LocalAurora.current
    Column(modifier.semantics(mergeDescendants = true) {}, horizontalAlignment = Alignment.CenterHorizontally) {
        Text(label, color = colors.dim, style = Type.small, maxLines = 1)
        Text(value, color = colors.text, style = Type.strong, textAlign = TextAlign.Center, maxLines = 2)
    }
}

@Composable
private fun DoneScreen(stage: Stage.Done, session: Session) {
    val colors = LocalAurora.current
    val format = LocalFormat.current
    val clean = stage.failed.isEmpty() && !stage.cancelled
    ScreenFrame(
        bottom = {
            if (stage.failed.isNotEmpty()) {
                GlowButton(stringResource(R.string.done_retry), session::retryFailed)
                GhostButton(stringResource(R.string.done_home), session::home)
            } else {
                GlowButton(stringResource(R.string.done_home), session::home)
            }
        },
    ) {
        Box(contentAlignment = Alignment.Center) {
            val all = (stage.saved + stage.skipped + stage.failed.size + stage.remaining).coerceAtLeast(1)
            AuroraRing(if (clean) 1f else (stage.saved + stage.skipped).toFloat() / all, Modifier.appear().size(220.dp)) {
                if (clean) {
                    DrawnCheck(Modifier.size(100.dp))
                } else {
                    Icon(painterResource(if (stage.cancelled) R.drawable.ic_close else R.drawable.ic_warn), null, Modifier.size(64.dp), colors.warn)
                }
            }
            if (clean) Particles(Modifier.matchParentSize().size(220.dp))
        }
        Headline(
            stringResource(
                when {
                    stage.cancelled -> R.string.done_title_cancelled
                    clean -> R.string.done_title
                    else -> R.string.done_title_failed
                },
            ),
            stage.target.ifEmpty { null },
        )
        GlassCard(Modifier.appear(3)) {
            Line(
                R.drawable.ic_check, stringResource(R.string.done_sent),
                pluralStringResource(R.plurals.files, stage.saved, format.count(stage.saved)) + " · " + format.bytes(stage.bytes),
            )
            Line(R.drawable.ic_monitor, stringResource(R.string.done_time), duration(stage.seconds))
            if (stage.remaining > 0) {
                Line(
                    R.drawable.ic_warn, stringResource(R.string.done_left),
                    pluralStringResource(R.plurals.files, stage.remaining, format.count(stage.remaining)),
                )
            }
        }
        if (stage.failed.isNotEmpty()) {
            GlassCard(Modifier.appear(4)) {
                Text(stringResource(R.string.done_failed_title), Modifier.semantics { heading() }, colors.text, style = Type.strong)
                for ((reason, files) in stage.failed.groupBy { it.reason }) {
                    Text(
                        stringResource(reasonText(reason)) + " (" + format.count(files.size) + ")",
                        Modifier.padding(top = 12.dp), colors.bad, style = Type.body,
                    )
                    for (file in files.take(5)) {
                        Text(file.item.path, color = colors.dim, style = Type.small, maxLines = 1, overflow = TextOverflow.MiddleEllipsis)
                    }
                    if (files.size > 5) {
                        Text(stringResource(R.string.and_more, format.count(files.size - 5)), color = colors.dim, style = Type.small)
                    }
                }
            }
        }
    }
}

private fun reasonText(reason: FailReason): Int = when (reason) {
    FailReason.UNREADABLE -> R.string.fail_unreadable
    FailReason.DISK_ERROR -> R.string.fail_disk
    FailReason.BAD_PATH -> R.string.fail_path
    FailReason.DAMAGED -> R.string.fail_damaged
    FailReason.CONNECTION -> R.string.fail_connection
    FailReason.REFUSED -> R.string.fail_refused
}

@Composable
private fun ProblemScreen(stage: Stage.Problem, session: Session, onScan: () -> Unit) {
    val colors = LocalAurora.current
    val context = LocalContext.current
    val pc = stage.pc.ifEmpty { "PC" }
    val (title, text) = when (stage.kind) {
        ProblemKind.NOT_NEXTWIN -> R.string.problem_not_nextwin to R.string.problem_not_nextwin_text
        ProblemKind.NEWER_APP_NEEDED -> R.string.problem_version to R.string.problem_version_text
        ProblemKind.DAMAGED_CODE -> R.string.problem_damaged to R.string.problem_damaged_text
        ProblemKind.EXPIRED_CODE -> R.string.problem_expired to R.string.problem_expired_text
        ProblemKind.OTHER_PHONE -> R.string.problem_other_phone to R.string.problem_other_phone_text
        ProblemKind.WRONG_PC -> R.string.problem_wrong_pc to R.string.problem_wrong_pc_text
        ProblemKind.UNREACHABLE -> R.string.problem_unreachable to R.string.problem_unreachable_text
        ProblemKind.LOST -> R.string.problem_lost to R.string.problem_lost_text
        ProblemKind.STOPPED_ON_PC -> R.string.problem_stopped to R.string.problem_stopped_text
        ProblemKind.DISK_FULL -> R.string.problem_disk to R.string.problem_disk_text
        ProblemKind.EMPTY_GALLERY -> R.string.problem_empty to R.string.problem_empty_text
        ProblemKind.GALLERY_ERROR -> R.string.problem_gallery to R.string.problem_gallery_text
        ProblemKind.OTHER -> R.string.problem_other to R.string.problem_other_text
    }
    val icon = when (stage.kind) {
        ProblemKind.UNREACHABLE, ProblemKind.LOST -> R.drawable.ic_wifi_off
        ProblemKind.DISK_FULL -> R.drawable.ic_disk
        ProblemKind.STOPPED_ON_PC, ProblemKind.OTHER_PHONE, ProblemKind.WRONG_PC -> R.drawable.ic_monitor
        ProblemKind.EMPTY_GALLERY, ProblemKind.GALLERY_ERROR -> R.drawable.ic_photo
        ProblemKind.NOT_NEXTWIN, ProblemKind.DAMAGED_CODE, ProblemKind.EXPIRED_CODE -> R.drawable.ic_qr
        else -> R.drawable.ic_warn
    }
    ScreenFrame(
        onBack = session::home,
        bottom = {
            if (stage.canResume) {
                GlowButton(stringResource(R.string.reconnect), session::reconnect)
                GhostButton(stringResource(R.string.scan_again), onScan)
            } else {
                GlowButton(stringResource(R.string.scan_again), onScan, icon = R.drawable.ic_qr)
                if (stage.kind == ProblemKind.EMPTY_GALLERY || stage.kind == ProblemKind.GALLERY_ERROR) {
                    GhostButton(stringResource(R.string.open_settings), { openAppSettings(context) })
                }
            }
        },
    ) {
        BigIcon(icon, colors.bad)
        val long = stage.kind == ProblemKind.UNREACHABLE
        Headline(stringResource(title, pc), if (long) null else stringResource(text))
        if (long) {
            GlassCard(Modifier.appear(2)) { Text(stringResource(text), color = colors.text, style = Type.body) }
        }
        if (stage.saved > 0) {
            val files = pluralStringResource(R.plurals.files, stage.saved, LocalFormat.current.count(stage.saved))
            GlassCard(Modifier.appear(3), padding = 14.dp) {
                Text(stringResource(R.string.problem_saved, files), Modifier.fillMaxWidth(), colors.good, style = Type.strong, textAlign = TextAlign.Center)
            }
        }
    }
}
