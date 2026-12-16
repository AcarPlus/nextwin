package com.acarplus.nextwin.ui

import androidx.annotation.DrawableRes
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.material3.ripple
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.State
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.BlurEffect
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathMeasure
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.TileMode
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.rotate
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.text
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay
import kotlin.math.cos
import kotlin.math.min
import kotlin.math.sin
import kotlin.random.Random

private val Gentle = CubicBezierEasing(0.16f, 1f, 0.3f, 1f)
private const val TAU = 6.2831855f

/** Slowly drifting colour clouds. Redrawn about 30 times a second; nothing is recomposed. */
@Composable
fun AuroraBackground(modifier: Modifier = Modifier) {
    val colors = LocalAurora.current
    val calm = LocalCalm.current
    val time = remember { mutableFloatStateOf(8f) }
    if (!calm) LaunchedEffect(Unit) {
        var last = 0L
        while (true) {
            withFrameNanos { now ->
                if (last != 0L) time.floatValue += ((now - last) / 1e9f).coerceAtMost(0.2f)
                last = now
            }
            delay(26)
        }
    }
    Canvas(modifier.fillMaxSize().background(colors.back)) {
        val t = time.floatValue
        fun cloud(color: Color, x: Float, y: Float, radius: Float, strength: Float) {
            val center = Offset(size.width * x, size.height * y)
            val r = size.maxDimension * radius
            drawCircle(
                Brush.radialGradient(
                    0f to color.copy(alpha = colors.cloud * strength),
                    0.35f to color.copy(alpha = colors.cloud * strength * 0.55f),
                    0.7f to color.copy(alpha = colors.cloud * strength * 0.14f),
                    1f to Color.Transparent,
                    center = center, radius = r,
                ),
                r, center,
            )
        }
        cloud(Violet, 0.15f + 0.16f * sin(t * 0.11f), 0.10f + 0.07f * cos(t * 0.13f), 0.52f, 1f)
        cloud(Teal, 0.95f + 0.13f * cos(t * 0.09f), 0.34f + 0.10f * sin(t * 0.12f), 0.42f, 0.75f)
        cloud(Pink, 0.10f + 0.18f * cos(t * 0.08f + 1f), 0.82f + 0.07f * sin(t * 0.10f), 0.44f, 0.62f)
        cloud(Violet, 0.85f + 0.12f * sin(t * 0.07f + 2f), 0.96f + 0.06f * cos(t * 0.11f), 0.40f, 0.7f)
    }
}

/** Entrance: from blurred and a little lower to sharp. [order] staggers the parts of a screen. */
@Composable
fun Modifier.appear(order: Int = 0): Modifier {
    if (LocalCalm.current) return this
    val shown = remember { Animatable(0f) }
    LaunchedEffect(Unit) {
        delay(40L + order * 65L)
        shown.animateTo(1f, tween(720, easing = Gentle))
    }
    return graphicsLayer {
        val v = shown.value
        alpha = v
        translationY = (1 - v) * 26.dp.toPx()
        val blur = (1 - v) * 14.dp.toPx()
        renderEffect = if (blur > 0.5f) BlurEffect(blur, blur, TileMode.Decal) else null
    }
}

@Composable
fun GlassCard(modifier: Modifier = Modifier, padding: Dp = 18.dp, content: @Composable ColumnScope.() -> Unit) {
    val colors = LocalAurora.current
    val shape = RoundedCornerShape(24.dp)
    Column(
        modifier
            .fillMaxWidth()
            .clip(shape)
            .background(colors.glass)
            .background(Brush.verticalGradient(0f to Color.White.copy(alpha = if (colors.dark) 0.07f else 0.4f), 0.5f to Color.Transparent))
            .border(1.dp, Brush.linearGradient(listOf(colors.glassEdge, colors.glassEdge.copy(alpha = 0.04f), colors.glassEdge.copy(alpha = 0.16f))), shape)
            .padding(padding),
        content = content,
    )
}

@Composable
private fun pressScale(source: MutableInteractionSource): State<Float> {
    val pressed by source.collectIsPressedAsState()
    return animateFloatAsState(if (pressed) 0.965f else 1f, spring(dampingRatio = 0.5f, stiffness = 600f), label = "press")
}

/** The one main action of a screen. */
@Composable
fun GlowButton(text: String, onClick: () -> Unit, modifier: Modifier = Modifier, @DrawableRes icon: Int? = null, enabled: Boolean = true) {
    val source = remember { MutableInteractionSource() }
    val scale by pressScale(source)
    val sheen = loop(4200)
    val shape = RoundedCornerShape(22.dp)
    Row(
        modifier
            .fillMaxWidth()
            .graphicsLayer { scaleX = scale; scaleY = scale; alpha = if (enabled) 1f else 0.5f }
            .drawBehind {
                for (i in 1..5) {
                    val grow = i * 4.dp.toPx()
                    drawRoundRect(
                        Brush.horizontalGradient(listOf(Violet, Pink)), Offset(-grow, -grow + 5.dp.toPx()),
                        Size(size.width + grow * 2, size.height + grow * 2), CornerRadius(22.dp.toPx() + grow), alpha = 0.055f,
                    )
                }
            }
            .clip(shape)
            .background(Brush.linearGradient(listOf(Color(0xFF4F46E5), Color(0xFF7A4DF0), Color(0xFFBF3D90))))
            .drawBehind {
                val x = (sheen.value * 2.4f - 0.7f) * size.width
                drawRect(
                    Brush.linearGradient(
                        listOf(Color.Transparent, Color.White.copy(alpha = 0.22f), Color.Transparent),
                        Offset(x, 0f), Offset(x + size.width * 0.28f, size.height),
                    ),
                )
            }
            .border(1.dp, Brush.verticalGradient(listOf(Color.White.copy(alpha = 0.45f), Color.Transparent)), shape)
            .clickable(source, ripple(color = Color.White), enabled, role = Role.Button, onClick = onClick)
            .heightIn(min = 62.dp)
            .padding(horizontal = 22.dp, vertical = 14.dp),
        Arrangement.Center, Alignment.CenterVertically,
    ) {
        if (icon != null) {
            Icon(painterResource(icon), null, Modifier.size(24.dp), Color.White)
            Spacer(Modifier.width(12.dp))
        }
        Text(text, color = Color.White, style = Type.strong.copy(fontSize = Type.number.fontSize), textAlign = TextAlign.Center)
    }
}

@Composable
fun GhostButton(text: String, onClick: () -> Unit, modifier: Modifier = Modifier, enabled: Boolean = true) {
    val colors = LocalAurora.current
    val source = remember { MutableInteractionSource() }
    val scale by pressScale(source)
    val shape = RoundedCornerShape(20.dp)
    Box(
        modifier
            .fillMaxWidth()
            .graphicsLayer { scaleX = scale; scaleY = scale; alpha = if (enabled) 1f else 0.5f }
            .clip(shape)
            .background(colors.glass)
            .border(1.dp, colors.glassEdge, shape)
            .clickable(source, ripple(), enabled, role = Role.Button, onClick = onClick)
            .heightIn(min = 54.dp)
            .padding(horizontal = 20.dp, vertical = 12.dp),
        Alignment.Center,
    ) { Text(text, color = colors.text, style = Type.strong, textAlign = TextAlign.Center) }
}

@Composable
fun RoundButton(@DrawableRes icon: Int, label: String, onClick: () -> Unit, modifier: Modifier = Modifier, tint: Color = LocalAurora.current.text, fill: Color = LocalAurora.current.glass) {
    Box(
        modifier.size(52.dp).clip(CircleShape).background(fill)
            .border(1.dp, LocalAurora.current.glassEdge, CircleShape)
            .clickable(onClickLabel = label, role = Role.Button, onClick = onClick),
        Alignment.Center,
    ) { Icon(painterResource(icon), label, Modifier.size(24.dp), tint) }
}

/** 0..1 for ever; stands still when animations are off. */
@Composable
fun loop(millis: Int): State<Float> {
    if (LocalCalm.current) return remember { mutableFloatStateOf(0f) }
    return rememberInfiniteTransition(label = "loop")
        .animateFloat(0f, 1f, infiniteRepeatable(tween(millis, easing = LinearEasing), RepeatMode.Restart), label = "loop")
}

/** A number that counts up to its value. */
@Composable
fun CountUp(value: Long, style: TextStyle, modifier: Modifier = Modifier, color: Color = LocalAurora.current.text, show: @Composable (Long) -> String) {
    val calm = LocalCalm.current
    val part = remember { Animatable(0f) }
    var from by remember { mutableLongStateOf(0L) }
    var to by remember { mutableLongStateOf(0L) }
    LaunchedEffect(value) {
        from += ((to - from) * part.value).toLong()
        to = value
        part.snapTo(0f)
        if (calm) part.snapTo(1f) else part.animateTo(1f, tween(if (from == 0L) 1100 else 450, easing = FastOutSlowInEasing))
    }
    val now = if (part.value >= 1f) to else from + ((to - from) * part.value.toDouble()).toLong()
    // Screen readers get the final number, not every step.
    val final = show(value)
    Text(show(now), modifier.clearAndSetSemantics { text = AnnotatedString(final) }, color, style = style)
}

private val RingColors = listOf(Teal, Violet, Pink, Teal)

private fun DrawScope.ringArc(start: Float, sweep: Float, width: Float, alpha: Float, brush: Brush) {
    val inset = width / 2
    drawArc(
        brush, start, sweep, false, Offset(inset, inset), Size(size.width - width, size.height - width), alpha,
        Stroke(width, cap = StrokeCap.Round),
    )
}

/** The glowing ring. [fraction] null = busy without a known end: a comet circles. */
@Composable
fun AuroraRing(fraction: Float?, modifier: Modifier = Modifier, content: @Composable BoxScope.() -> Unit) {
    val colors = LocalAurora.current
    val calm = LocalCalm.current
    val drawn by animateFloatAsState(fraction ?: 0f, if (calm) tween(0) else tween(900, easing = FastOutSlowInEasing), label = "ring")
    val spin by loop(if (fraction == null) 1500 else 2600)
    Box(modifier.aspectRatio(1f), Alignment.Center) {
        Canvas(Modifier.fillMaxSize().padding(14.dp)) {
            val width = size.minDimension * 0.055f
            val inset = width / 2
            drawCircle(colors.track, size.minDimension / 2 - inset, style = Stroke(width))
            val brush = Brush.sweepGradient(RingColors, center)
            if (fraction == null) {
                rotate(if (calm) -90f else spin * 360f - 90f) {
                    val tail = Brush.sweepGradient(0f to Color.Transparent, 0.45f to Violet, 0.68f to Pink, 0.75f to Teal, 0.751f to Color.Transparent)
                    ringArc(0f, 262f, width * 2.2f, 0.16f, tail)
                    ringArc(4f, 262f, width, 1f, tail)
                }
            } else {
                rotate(-90f) {
                    val sweep = drawn * 360f
                    if (sweep > 0.2f) {
                        for (i in 3 downTo 1) {
                            val glow = width * (1 + i * 0.55f)
                            drawArc(
                                brush, 0f, sweep, false, Offset(inset, inset), Size(size.width - width, size.height - width), 0.09f,
                                Stroke(glow, cap = StrokeCap.Round),
                            )
                        }
                        ringArc(0f, sweep, width, 1f, brush)
                        // A light runs along the finished part.
                        if (!calm && sweep > 8f) {
                            val at = spin * (sweep + 40f) - 40f
                            val a = at.coerceAtLeast(0f)
                            val b = min(at + 34f, sweep)
                            if (b > a) ringArc(a, b - a, width * 0.5f, 0.5f, Brush.linearGradient(listOf(Color.White, Color.White)))
                        }
                        val angle = sweep / 360f * TAU
                        val r = size.minDimension / 2 - inset
                        val head = center + Offset(cos(angle) * r, sin(angle) * r)
                        drawCircle(Brush.radialGradient(listOf(Color.White.copy(alpha = 0.7f), Color.Transparent), head, width * 1.5f), width * 1.5f, head)
                        drawCircle(Color.White, width * 0.26f, head)
                    }
                }
            }
        }
        content()
    }
}

/** A tick that is drawn stroke by stroke. */
@Composable
fun DrawnCheck(modifier: Modifier = Modifier, color: Color = LocalAurora.current.good) {
    val calm = LocalCalm.current
    val part = remember { Animatable(if (calm) 1f else 0f) }
    LaunchedEffect(Unit) { if (!calm) { delay(650); part.animateTo(1f, tween(520, easing = Gentle)) } }
    Canvas(modifier) {
        val path = Path().apply {
            moveTo(size.width * 0.18f, size.height * 0.54f)
            lineTo(size.width * 0.42f, size.height * 0.76f)
            lineTo(size.width * 0.84f, size.height * 0.27f)
        }
        val measure = PathMeasure().apply { setPath(path, false) }
        val piece = Path()
        measure.getSegment(0f, measure.length * part.value, piece, true)
        if (part.value > 0f) drawPath(piece, color, style = Stroke(size.width * 0.09f, cap = StrokeCap.Round, join = StrokeJoin.Round))
    }
}

private class Spark(random: Random) {
    val angle = random.nextFloat() * TAU
    val speed = 0.35f + random.nextFloat() * 0.75f
    val size = 2f + random.nextFloat() * 4.5f
    val color = listOf(Teal, Violet, Pink, Color.White)[random.nextInt(4)]
    val delay = random.nextFloat() * 0.18f
    val spin = random.nextFloat() * 4f
}

/** One burst of light after success. */
@Composable
fun Particles(modifier: Modifier = Modifier) {
    if (LocalCalm.current) return
    val sparks = remember { Random(7).let { r -> List(90) { Spark(r) } } }
    val time = remember { Animatable(0f) }
    LaunchedEffect(Unit) { delay(700); time.animateTo(1f, tween(2600, easing = LinearEasing)) }
    Canvas(modifier) {
        if (time.value <= 0f || time.value >= 1f) return@Canvas
        for (spark in sparks) {
            val t = ((time.value - spark.delay) / (1 - spark.delay)).coerceIn(0f, 1f)
            if (t <= 0f) continue
            val way = (1 - (1 - t) * (1 - t) * (1 - t)) * spark.speed * size.minDimension * 0.62f
            val sway = sin(t * 9f + spark.spin) * 6.dp.toPx()
            val at = center + Offset(cos(spark.angle) * way + sway, sin(spark.angle) * way + t * t * size.minDimension * 0.22f)
            val r = spark.size.dp.toPx() / 2 * (1 - t * 0.5f)
            val fade = (1 - t) * (1 - t)
            drawCircle(spark.color, r * 3f, at, fade * 0.18f)
            drawCircle(spark.color, r, at, fade)
        }
    }
}

/** Where we are: connect, gallery, compare, back up. Light runs along the active step. */
@Composable
fun StageBar(labels: List<String>, active: Int, modifier: Modifier = Modifier) {
    val colors = LocalAurora.current
    val run by loop(1600)
    Row(modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp)) {
        labels.forEachIndexed { index, label ->
            val fill by animateFloatAsState(if (index <= active) 1f else 0f, tween(if (LocalCalm.current) 0 else 600, easing = Gentle), label = "step")
            Column(Modifier.weight(1f), horizontalAlignment = Alignment.CenterHorizontally) {
                Canvas(Modifier.fillMaxWidth().height(5.dp)) {
                    val round = CornerRadius(size.height / 2)
                    drawRoundRect(colors.track, cornerRadius = round)
                    if (fill > 0f) {
                        val brush = if (index == active) Brush.horizontalGradient(listOf(Violet, Pink)) else Brush.horizontalGradient(listOf(Teal, Violet))
                        drawRoundRect(brush, size = Size(size.width * fill, size.height), cornerRadius = round, alpha = if (index == active) 0.65f else 1f)
                    }
                    if (index == active) {
                        val x = size.width * (run * 1.5f - 0.35f)
                        drawRoundRect(
                            Brush.horizontalGradient(listOf(Color.Transparent, Color.White, Color.Transparent), x, x + size.width * 0.4f),
                            cornerRadius = round,
                        )
                    }
                }
                Text(
                    label, Modifier.padding(top = 8.dp), if (index == active) colors.text else colors.dim, maxLines = 1,
                    style = Type.small,
                )
            }
        }
    }
}
