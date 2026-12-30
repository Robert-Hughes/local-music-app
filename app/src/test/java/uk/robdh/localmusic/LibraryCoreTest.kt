package uk.robdh.localmusic

import org.junit.Test
import org.junit.Assert.*
import java.io.ByteArrayOutputStream
import java.io.ByteArrayInputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder

class LibraryCoreTest {
    private val a = Track("Artist/Alpha.flac","a",mapOf("RATING" to listOf("3"),"ADDED" to listOf("2026-12-17T10:00:01Z"),"SEASON" to listOf("Christmas")))
    private val b = Track("Artist/Beta.flac","b",mapOf("RATING" to listOf("4"),"ADDED" to listOf("2026-12-17T10:00:02Z"),"SEASON" to listOf("Christmas"),"SEASONAL_ONLY" to listOf("1")))
    private val c = Track("Other/Beta.flac","c",mapOf("RATING" to listOf("0")))
    @Test fun playlistNavigationAlwaysIncludesBuiltInsAndCustomLists() {
        assertEquals(listOf("Main","All","Christmas"),LibraryCore.playlistNames(emptyList()))
        assertEquals(listOf("Main","All","Christmas","Driving","Workout"),
            LibraryCore.playlistNames(listOf(MusicList("Workout",listOf(a)),MusicList("Driving",listOf(b)),MusicList("Main",listOf(a)))))
    }
    @Test fun realPlaylistNamedEverythingIsNotSilentlyRemoved() {
        assertEquals(listOf("Main","All","Christmas","Everything"),
            LibraryCore.playlistNames(listOf(MusicList("Everything",listOf(c)))))
    }
    @Test fun fastScrollPreservesOrderAndShowsCurrentPosition() {
        assertEquals(-1,LibraryCore.fastScrollIndex(0,0.5f))
        assertEquals(0,LibraryCore.fastScrollIndex(100,0f))
        assertEquals(50,LibraryCore.fastScrollIndex(101,0.5f))
        assertEquals(99,LibraryCore.fastScrollIndex(100,1f))
        assertEquals("721/981",LibraryCore.scrollPosition(720,981))
        assertEquals("1/1060",LibraryCore.scrollPosition(0,1060))
        assertEquals("981/981",LibraryCore.scrollPosition(980,981))
        assertEquals("",LibraryCore.scrollPosition(-1,0))
    }
    @Test fun generatedPlaylistsRespectRules() {
        val lists=LibraryCore.generated(listOf(a,b,c)).associateBy{it.name}
        assertEquals(listOf(a),lists["Main"]!!.tracks)
        assertEquals(listOf(b,a),lists["Christmas"]!!.tracks)
        assertEquals(listOf(b,a),lists["All"]!!.tracks)
    }
    @Test fun playlistOrderBomAndWindowsPaths() {
        val list=LibraryCore.playlist("Main","Main.m3u8","\uFEFF#EXTM3U\r\nArtist\\Beta.flac\r\nD:\\Example\\Music\\Artist\\Alpha.flac\r\nOther/Beta.flac\r\nmissing.flac",listOf(a,b,c))
        assertEquals(listOf(b,a,c),list.tracks)
        assertEquals(listOf("missing.flac"),list.missing)
    }
    @Test fun rejectsAmbiguousBareNames() {
        val list=LibraryCore.playlist("Test","Test.m3u","Beta.flac",listOf(a,b,c))
        assertTrue(list.tracks.isEmpty());assertEquals(1,list.missing.size)
    }
    @Test fun flacVorbisMultipleCustomTags() {
        val comments=listOf("TITLE=Test", "SEASON=Christmas","SEASON=Winter","rating=3","ADDED=2026-12-01T00:00:00Z")
        val buf=ByteArrayOutputStream()
        fun int(v:Int){buf.write(ByteBuffer.allocate(4).order(ByteOrder.LITTLE_ENDIAN).putInt(v).array())}
        fun str(s:String){val bytes=s.toByteArray();int(bytes.size);buf.write(bytes)}
        str("test");int(comments.size);comments.forEach(::str)
        val payload=buf.toByteArray()
        val flac=ByteArrayOutputStream().apply {
            write("fLaC".toByteArray());write(132);write((payload.size shr 16) and 255);write((payload.size shr 8) and 255);write(payload.size and 255);write(payload)
        }.toByteArray()
        val (tags,_)=LibraryCore.readFlac(ByteArrayInputStream(flac))
        assertEquals(listOf("Christmas","Winter"),tags["SEASON"])
        assertEquals(listOf("3"),tags["RATING"])
    }
}
