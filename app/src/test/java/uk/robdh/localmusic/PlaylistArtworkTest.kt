package uk.robdh.localmusic

import org.junit.Assert.*
import org.junit.Test

class PlaylistArtworkTest {
    private fun art(path:String, modified:Long=100, size:Long=20) = PlaylistArt(path, "content://test/"+path, modified, size)

    @Test fun exactBaseNameAndDirectoryOnly() {
        val same=art("lists/MAIN.PNG")
        val candidates=listOf(art("Main.png"), art("lists/other/Main.png"), art("lists/Main extra.jpg"), art("lists/Main.gif"), same)
        assertEquals(same, PlaylistArtworkMatcher.find("lists/Main.m3u",candidates))
        assertNull(PlaylistArtworkMatcher.find("lists/Missing.m3u",candidates))
        assertNull(PlaylistArtworkMatcher.find("lists/Main.flac",candidates))
        assertNull(PlaylistArtworkMatcher.find("Lists/Main.m3u",candidates))
    }

    @Test fun rootM3u8AndExtensionPreference() {
        val png=art("ALL.png")
        val jpg=art("All.JPG")
        val jpeg=art("All.jpeg")
        assertEquals(png,PlaylistArtworkMatcher.find("all.M3U8",listOf(jpeg,jpg,png)))
        assertEquals(jpg,PlaylistArtworkMatcher.find("all.M3U8",listOf(jpeg,jpg)))
        assertEquals(jpeg,PlaylistArtworkMatcher.find("all.M3U8",listOf(jpeg)))
    }

    @Test fun deterministicAcrossProviderEnumerationOrder() {
        val a=art("Main.PNG")
        val b=art("main.png")
        assertEquals(a,PlaylistArtworkMatcher.find("Main.m3u",listOf(a,b)))
        assertEquals(a,PlaylistArtworkMatcher.find("Main.m3u",listOf(b,a)))
    }

    @Test fun modificationAndSizeInvalidateArtworkRevision() {
        val initial=art("Main.png")
        assertNotEquals(initial.cacheKey,initial.copy(modified=101).cacheKey)
        assertNotEquals(initial.cacheKey,initial.copy(size=21).cacheKey)
        assertNotEquals(initial.cacheKey,initial.copy(uri="content://other/Main.png").cacheKey)
        assertEquals(initial.cacheKey,initial.copy().cacheKey)
    }
}
