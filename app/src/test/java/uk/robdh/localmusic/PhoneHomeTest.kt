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

    @Test fun selectingFilteredOccurrenceQueuesExactlyTheDisplayOrderWhileButtonsIgnoreFilters() {
        val snap=Snapshot(listOf(a,b,c),listOf(MusicList("Main",listOf(b,a,c,b))),emptyList())
        // Two occurrences of the same ID are distinct selections.
        val shown=listOf(b,b)
        val clicked=PhoneHome.selectedTrackQueue(shown,1,"Main","  example  ",true)!!
        assertEquals(shown,clicked.tracks)
        assertEquals(1,clicked.position)
        assertEquals("Main · Search: example",clicked.title)
        assertEquals(DetailQueue(listOf(b,a,c,b),"Main",0),PhoneHome.collectionQueue(snap,"Main",false))
        assertEquals(DetailQueue(listOf(a,b,c),"Library",0),PhoneHome.collectionQueue(snap,"Main",true))
        assertEquals("Library (filtered)",PhoneHome.selectedTrackQueue(shown,0,"Library","",true)?.title)
        assertEquals("Main",PhoneHome.selectedTrackQueue(snap.lists[0].tracks,1,"Main","",false)?.title)
        assertNull(PhoneHome.selectedTrackQueue(shown,2,"Main","",false))
        assertNull(PhoneHome.selectedTrackQueue(emptyList(),0,"Main","nothing",false))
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
