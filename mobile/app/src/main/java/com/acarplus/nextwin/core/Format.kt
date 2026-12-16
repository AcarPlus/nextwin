package com.acarplus.nextwin.core

import java.text.NumberFormat
import java.util.Locale

/** Numbers and sizes the way the PC shows them (1 GB = 1024 MB), in the language of the app. */
class Format(locale: Locale) {
    private val whole = NumberFormat.getIntegerInstance(locale)
    private val tenth = NumberFormat.getNumberInstance(locale).apply { minimumFractionDigits = 1; maximumFractionDigits = 1 }

    fun count(value: Number): String = whole.format(value)

    fun bytes(value: Long): String {
        var amount = value.toDouble()
        var unit = 0
        while (amount >= 1000 && unit < UNITS.lastIndex) {
            amount /= 1024
            unit++
        }
        val text = if (unit == 0 || amount >= 99.95) whole.format(Math.round(amount)) else tenth.format(amount)
        return "$text ${UNITS[unit]}"
    }

    private companion object {
        val UNITS = listOf("B", "KB", "MB", "GB", "TB")
    }
}
