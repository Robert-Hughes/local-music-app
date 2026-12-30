package uk.robdh.localmusic

import org.junit.Assert.*
import org.junit.Test

class PhoneHomeTest {
    private val a=Track("a.flac","content://test/a",emptyMap())
    private val b=Track("b.flac","content://test/b",emptyMap())
    private val c=Track("c.flac","content://test/c",emptyMap())

    @Test fun collectionsHaveExistingOrderArtworkAndSeparateLibrary() {
        val art=PlaylistArt("Main.png","content://test/Main.png",50,12)
        val snapshot=Snapshot(listOf(a,b,c),listOf(
            MusicList("Other",listOf(c)),
            MusicList("Christmas",listOf(b)),
            MusicList("All",listOf(a,b)),
            MusicList("Main",listOf(b,a,b),artwork=art)
        ),emptyList())
        val cards=PhoneHome.collections(snapshot)
        assertEquals(listOf("Main","All","Christmas","Other","Library"),cards.map{it.title})
        assertEquals(listOf(b,a,b),cards.first().tracks)
        assertEquals(art,cards.first().artwork)
        assertFalse(cards.first().isLibrary)
        assertTrue(cards.last().isLibrary)
        assertEquals(snapshot.tracks,cards.last().tracks)
        assertNull(cards.last().artwork)
    }

    @Test fun doesNotFabricatePlaylistCardsAndPreservesNamedLibraryPlaylist() {
        val snapshot=Snapshot(listOf(a),listOf(MusicList("Library",listOf(a))),emptyList())
        val cards=PhoneHome.collections(snapshot)
        assertEquals(2,cards.size)
        assertFalse(cards.first().isLibrary)
        assertTrue(cards.last().isLibrary)
        assertEquals(listOf("Library"),PhoneHome.collections(Snapshot(emptyList(),emptyList(),emptyList())).map{it.title})
    }
}
