package uk.rob.localmusic

import org.junit.Assert.*
import org.junit.Test

class CarBrowseTest {
    private fun track(title:String,artist:String,album:String="Unknown",genre:String="Pop")=
        Track("$title.flac","uri:$title",mapOf("TITLE" to listOf(title),"ARTIST" to listOf(artist),"ALBUM" to listOf(album),"GENRE" to listOf(genre)))
    @Test fun sectionsPreserveEveryIndex() {
        val sections=CarBrowse.sections(981)
        assertEquals(10,sections.size)
        assertEquals(0..99,sections.first())
        assertEquals(900..980,sections.last())
        assertEquals((0 until 981).toList(),sections.flatMap{it.toList()})
        assertTrue(CarBrowse.sections(0).isEmpty())
        assertEquals(listOf(0..99),CarBrowse.sections(100))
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
    @Test fun playlistNamesMatchWithoutSorting() {
        val lists=listOf(MusicList("Christmas II",emptyList()),MusicList("Main",emptyList()),MusicList("Christmas",emptyList()))
        assertEquals(listOf("Christmas II","Christmas"),CarBrowse.matchingLists(lists,"CHRISTMAS").map{it.name})
    }
}
