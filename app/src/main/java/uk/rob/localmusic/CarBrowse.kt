package uk.rob.localmusic

import java.text.Normalizer
import java.util.Locale

/** Order-preserving browsing and search shared by media-browser and voice requests. */
object CarBrowse {
    const val SECTION_SIZE = 100
    fun sections(size: Int): List<IntRange> =
        (0 until size step SECTION_SIZE).map { it until minOf(it + SECTION_SIZE, size) }

    private fun normalized(text: String): String =
        Normalizer.normalize(text, Normalizer.Form.NFD)
            .replace(Regex("\\p{M}+"), "").lowercase(Locale.ROOT)

    fun matches(track: Track, query: String): Boolean {
        val words = normalized(query).trim().split(Regex("\\s+")).filter { it.isNotBlank() }
        val haystack = normalized(listOf(track.title, track.artist, track.album, track.tag("GENRE")).joinToString(" "))
        return words.all { it in haystack }
    }

    fun search(tracks: List<Track>, query: String): List<IndexedValue<Track>> =
        if(query.isBlank()) emptyList() else tracks.withIndex().filter { matches(it.value, query) }

    fun matchingLists(lists: List<MusicList>, query: String): List<MusicList> =
        if(query.isBlank()) emptyList() else lists.filter { normalized(it.name).contains(normalized(query.trim())) }
}
