package com.acarplus.nextwin.core

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Test
import java.util.Base64

class PairingLinkTest {
    private val key = ByteArray(16) { it.toByte() }.b64()
    private val print = ByteArray(32) { (it * 7).toByte() }
    private fun ByteArray.b64() = Base64.getUrlEncoder().withoutPadding().encodeToString(this)
    private fun link(
        v: String = "1", h: String = "192.168.1.20,10.0.0.3", p: String = "47653",
        k: String = key, f: String = print.b64(), n: String = "Masa%C3%BCst%C3%BC+1",
    ) = "nextwin://pair?v=$v&h=$h&p=$p&k=$k&f=$f&n=$n"

    private fun ok(text: String) = (PairingLink.parse(text) as PairingLink.Result.Ok).link
    private fun bad(text: String?) = (PairingLink.parse(text) as PairingLink.Result.Bad).problem

    @Test fun readsEveryField() {
        val link = ok(link())
        assertEquals(listOf("192.168.1.20", "10.0.0.3"), link.hosts)
        assertEquals(47653, link.port)
        assertEquals(key, link.key)
        assertArrayEquals(print, link.fingerprint)
        assertEquals("Masaüstü 1", link.pcName)
    }

    @Test fun ignoresUnknownFieldsAndSpaces() {
        assertEquals(47653, ok("  " + link() + "&x=1&y  ").port)
        assertEquals(47653, ok(link().replace("nextwin://pair", "NEXTWIN://PAIR")).port)
    }

    @Test fun refusesOtherCodes() {
        assertEquals(PairingLink.Problem.NOT_NEXTWIN, bad("https://example.com"))
        assertEquals(PairingLink.Problem.NOT_NEXTWIN, bad(null))
        assertEquals(PairingLink.Problem.NEWER_VERSION, bad(link(v = "2")))
    }

    @Test fun refusesDamagedCodes() {
        val damaged = listOf(
            link(p = "0"), link(p = "70000"), link(k = "abc"), link(f = "abc"), link(h = ""),
            link(h = "pc.local"), link(h = "300.1.1.1"), link(n = "%ZZ"), link(k = "***"),
        )
        for (text in damaged) assertEquals(text, PairingLink.Problem.DAMAGED, bad(text))
    }

    @Test fun onlyLocalAddresses() {
        assertEquals(listOf("172.20.0.1"), ok(link(h = "8.8.8.8,172.20.0.1")).hosts)
        assertEquals(PairingLink.Problem.DAMAGED, bad(link(h = "8.8.8.8,172.32.0.1")))
    }

    @Test fun neverPrintsTheKey() = assertFalse(ok(link()).toString().contains(key))
}
