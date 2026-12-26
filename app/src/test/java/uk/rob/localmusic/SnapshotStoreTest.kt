package uk.rob.localmusic

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import org.junit.Assert.*
import org.junit.Test

class SnapshotStoreTest {
    private val a=Track("Artist/One.flac","content://test/one",mapOf("TITLE" to listOf("One"),"GENRE" to listOf("Rock","Pop"),"RATING" to listOf("3")),12345)
    private val b=Track("Artist/Two.flac","content://test/two",mapOf("TITLE" to listOf("Two"),"SEASON" to listOf("Christmas")),23456)
    private val snap=Snapshot(listOf(a,b),listOf(MusicList("Main",listOf(b,a,b),listOf("missing.flac")),MusicList("All",listOf(a,b)),MusicList("Christmas",listOf(b))),listOf("tag error"))
    private fun bytes():ByteArray=ByteArrayOutputStream().also{SnapshotStore.write(it,"content://tree/music",snap)}.toByteArray()
    @Test fun roundTripPreservesTrackOrderTagsAndPlaylistDuplicates(){
        val restored=SnapshotStore.read(ByteArrayInputStream(bytes()),"content://tree/music")
        assertEquals(snap,restored)
        assertSame(restored.tracks[1],restored.lists[0].tracks[0])
    }
    @Test fun rootMismatchRejected(){
        assertThrows(IllegalArgumentException::class.java){SnapshotStore.read(ByteArrayInputStream(bytes()),"content://tree/other")}
    }
    @Test fun truncatedSnapshotRejected(){
        assertThrows(Exception::class.java){SnapshotStore.read(ByteArrayInputStream(bytes().dropLast(3).toByteArray()),"content://tree/music")}
    }
    @Test fun invalidVersionRejected(){
        val data=bytes(); data[3]=99
        assertThrows(IllegalArgumentException::class.java){SnapshotStore.read(ByteArrayInputStream(data),"content://tree/music")}
    }
    @Test fun emptyLibraryRoundTrips(){
        val empty=Snapshot(emptyList(),listOf(MusicList("Main",emptyList())),emptyList())
        val out=ByteArrayOutputStream()
        SnapshotStore.write(out,"tree",empty)
        assertEquals(empty,SnapshotStore.read(ByteArrayInputStream(out.toByteArray()),"tree"))
    }
}
