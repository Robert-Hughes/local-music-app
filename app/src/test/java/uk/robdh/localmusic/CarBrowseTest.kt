package uk.robdh.localmusic

import org.junit.Assert.*
import org.junit.Test

class CarBrowseTest {
    private fun track(title:String,artist:String,album:String="Unknown",genre:String="Pop")=
        Track("$title.flac","uri:$title",mapOf("TITLE" to listOf(title),"ARTIST" to listOf(artist),"ALBUM" to listOf(album),"GENRE" to listOf(genre)))
    @Test fun sectionsPreserveEveryIndex() {
        val sections=CarBrowse.sections(981)
        assertEquals(10,sections.size)
        assertEquals(20,CarBrowse.directCount(981))
        assertEquals(20..99,sections.first())
        assertEquals(900..980,sections.last())
        assertEquals((0 until 981).toList(),(0 until CarBrowse.directCount(981)).toList()+sections.flatMap{it.toList()})
        assertTrue(CarBrowse.sections(0).isEmpty())
        assertEquals(100,CarBrowse.directCount(100))
        assertTrue(CarBrowse.sections(100).isEmpty())
        assertEquals(listOf(20..99,100..100),CarBrowse.sections(101))
        assertEquals(20..99,CarBrowse.section(101,20))
        assertEquals(100..100,CarBrowse.section(101,100))
        assertNull(CarBrowse.section(981,0))
        assertNull(CarBrowse.section(981,21))
    }
    @Test fun directPrefixAndSectionsNeverOverlapOrMissSongs() {
        for(size in listOf(0,1,20,50,99,100,101,199,200,201,981,1060)) {
            assertEquals((0 until size).toList(),(0 until CarBrowse.directCount(size)).toList()+CarBrowse.sections(size).flatMap{it.toList()})
        }
    }
    @Test fun inferQueueTitleOnlyForExactUnambiguousMatches() {
        val a=track("A","Artist");val b=track("B","Artist")
        val library=listOf(a,b)
        val main=MusicList("Main",listOf(b,a))
        assertEquals("Main",CarBrowse.inferQueueTitle(library,listOf(main),listOf(b.uri,a.uri)))
        assertEquals("Library",CarBrowse.inferQueueTitle(library,listOf(main),listOf(a.uri,b.uri)))
        assertNull(CarBrowse.inferQueueTitle(library,listOf(main),listOf(a.uri)))
        assertNull(CarBrowse.inferQueueTitle(library,listOf(main,MusicList("Other",listOf(b,a))),listOf(b.uri,a.uri)))
        assertNull(CarBrowse.inferQueueTitle(library,listOf(main),emptyList()))
    }
    @Test fun searchKeepsOriginalOrderAndDuplicates() {
        val a=track("Zebra","Alice");val b=track("Apple","Alice")
        val found=CarBrowse.search(listOf(a,track("Banana","Bob"),b,a),"alice")
        assertEquals(listOf(0,2,3),found.map{it.index})
        assertEquals(listOf(a,b,a),found.map{it.value})
    }
    @Test fun searchHandlesDiacriticsCaseAndMultipleFields() {
        val a=track("Étoile","Example Artist","Night Sky","Classical")
        assertTrue(CarBrowse.matches(a,"etoile ARTIST"))
        assertTrue(CarBrowse.matches(a,"night classical"))
        assertFalse(CarBrowse.matches(a,"etoile missing"))
        assertTrue(CarBrowse.search(listOf(a)," ").isEmpty())
    }
    @Test fun voiceSearchUsesSharedSelectionAndRejectsUnmatchedQueries() {
        val a=track("Zebra","Alice")
        val b=track("Apple","Bob")
        val tracks=listOf(a,b)
        val lists=listOf(MusicList("Main",listOf(b,a)),MusicList("Example",listOf(a)))
        assertEquals(listOf(b,a) to "Main",CarBrowse.voiceSelection(tracks,lists,""))
        assertEquals(listOf(a) to "Example",CarBrowse.voiceSelection(tracks,lists,"example"))
        assertEquals(listOf(a) to "Search results",CarBrowse.voiceSelection(tracks,lists,"Alice"))
        assertEquals(emptyList<Track>() to "Search results",CarBrowse.voiceSelection(tracks,lists,"unknown recording"))
    }
    @Test fun selectingAnySearchPageUsesAllMatchesAndExactOccurrence() {
        val a=track("A","Alice"); val b=track("B","Alice"); val other=track("C","Bob")
        val tracks=listOf(a,other,b,a)
        val scope=CarBrowse.searchScope(tracks,"  Alice  ")
        assertEquals(listOf(a,b,a),scope.tracks)
        // Page two, offset 0, duplicates the first result; must start at occurrence two.
        val result=CarBrowse.resolveSearchId(tracks,scope.idAt(2))!!
        assertEquals(listOf(a,b,a),result.tracks)
        assertEquals(2,result.position)
        assertEquals("Library · Search: Alice",result.title)
        assertNotEquals(scope.idAt(0),scope.idAt(2))
        assertNull(CarBrowse.resolveSearchId(listOf(b,other,a,a),scope.idAt(2)))
        assertNull(CarBrowse.resolveSearchId(listOf(a,other,b),scope.idAt(2)))
        assertNull(CarBrowse.resolveSearchId(tracks,scope.idAt(2).replace("/2/","/99/")))
        assertNull(CarBrowse.resolveSearchId(tracks,"search/not+base64/0/invalid"))
    }

    @Test fun searchIdsRoundTripUnicodeAndSlashQuery() {
        val song=track("Sun / Moon","Étoile")
        val query="Sun / Moon Étoile"
        val scope=CarBrowse.searchScope(listOf(song),query)
        // The query itself cannot introduce an extra path component.
        val id=scope.idAt(0)
        assertEquals(4,id.split('/').size)
        assertEquals(CarBrowse.SearchSelection(listOf(song),0,"Library · Search: $query"),
            CarBrowse.resolveSearchId(listOf(song),id))
    }

    @Test fun playlistNamesMatchWithoutSorting() {
        val lists=listOf(MusicList("Christmas II",emptyList()),MusicList("Main",emptyList()),MusicList("Christmas",emptyList()))
        assertEquals(listOf("Christmas II","Christmas"),CarBrowse.matchingLists(lists,"CHRISTMAS").map{it.name})
    }
}
