package com.acarplus.nextwin.core

import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonObjectBuilder
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream

/** The other side said something that does not fit the protocol. */
class ProtocolException(message: String) : IOException(message)

/** Frames: 4-byte big-endian length + UTF-8 JSON object with a string "t". */
object Frames {
    const val MAX = 4 * 1024 * 1024

    fun message(type: String, build: JsonObjectBuilder.() -> Unit = {}): JsonObject = buildJsonObject {
        put("t", type)
        build()
    }

    fun write(out: OutputStream, message: JsonObject) {
        val body = message.toString().toByteArray(Charsets.UTF_8)
        if (body.size > MAX) throw ProtocolException("message too long")
        // One write, so that a small message is one TLS record and one packet.
        val frame = ByteArray(body.size + 4)
        frame[0] = (body.size ushr 24).toByte()
        frame[1] = (body.size ushr 16).toByte()
        frame[2] = (body.size ushr 8).toByte()
        frame[3] = body.size.toByte()
        body.copyInto(frame, 4)
        out.write(frame)
        out.flush()
    }

    fun read(input: InputStream): JsonObject {
        val head = readFully(input, 4)
        val length = ((head[0].toInt() and 0xff) shl 24) or ((head[1].toInt() and 0xff) shl 16) or
            ((head[2].toInt() and 0xff) shl 8) or (head[3].toInt() and 0xff)
        if (length !in 2..MAX) throw ProtocolException("bad message length")
        val body = readFully(input, length)
        val parsed = try {
            Json.parseToJsonElement(String(body, Charsets.UTF_8)) as? JsonObject
        } catch (_: SerializationException) {
            null
        } ?: throw ProtocolException("not a JSON object")
        if ((parsed["t"] as? JsonPrimitive)?.isString != true) throw ProtocolException("message without type")
        return parsed
    }

    private fun readFully(input: InputStream, count: Int): ByteArray {
        val data = ByteArray(count)
        var at = 0
        while (at < count) {
            val n = input.read(data, at, count - at)
            if (n < 0) throw EOFException("connection closed")
            at += n
        }
        return data
    }
}

val JsonObject.type: String get() = text("t")
fun JsonObject.text(name: String): String = (this[name] as? JsonPrimitive)?.contentOrNull.orEmpty()
fun JsonObject.long(name: String, default: Long = 0): Long = (this[name] as? JsonPrimitive)?.longOrNull ?: default
