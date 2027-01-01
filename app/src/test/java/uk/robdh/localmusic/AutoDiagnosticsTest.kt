package uk.robdh.localmusic

import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class AutoDiagnosticsTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun retainedAcrossWriterRestart() {
        val dir = temp.newFolder()
        DiagnosticFileRing(dir, maxBytes = 32, fileCount = 3).append("first process")
        DiagnosticFileRing(dir, maxBytes = 32, fileCount = 3).append("second process")
        assertEquals(listOf("first process", "second process"), dir.resolve("auto.log").readLines())
    }

    @Test fun rotatesInChronologicalOrderAndRemainsBounded() {
        val dir = temp.newFolder()
        val ring = DiagnosticFileRing(dir, maxBytes = 8, fileCount = 3)
        for (n in 1..9) ring.append("row$n")
        assertEquals("row9\n", dir.resolve("auto.log").readText())
        assertEquals("row8\n", dir.resolve("auto.log.1").readText())
        assertEquals("row7\n", dir.resolve("auto.log.2").readText())
        assertEquals(3, dir.listFiles()!!.size)
        assertTrue(dir.listFiles()!!.all { it.length() <= 8 })
        assertTrue(dir.listFiles()!!.sumOf { it.length() } <= 24)
    }

    @Test fun utf8BytesAndSingleOversizeRecordHandled() {
        val dir = temp.newFolder()
        val ring = DiagnosticFileRing(dir, maxBytes = 8, fileCount = 2)
        ring.append("ééé")
        ring.append("too big for one segment")
        assertEquals("ééé\n", dir.resolve("auto.log").readText())
        ring.append("éé")
        assertEquals("éé\n", dir.resolve("auto.log").readText())
        assertEquals("ééé\n", dir.resolve("auto.log.1").readText())
    }

    @Test fun errorsRetainClassAndLocationWithoutSensitiveMessages() {
        val failure = IllegalStateException("content://secret/track",
            IllegalArgumentException("C:/personal/music/filename"))
        val safe = AutoDiagnostics.safeFailure(failure)
        assertTrue(safe.contains("IllegalStateException"))
        assertTrue(safe.contains("IllegalArgumentException"))
        assertTrue(safe.contains("errorsRetainClassAndLocationWithoutSensitiveMessages"))
        assertFalse(safe.contains("content://secret"))
        assertFalse(safe.contains("personal/music"))
    }
}
