package uk.rob.localmusic

import java.text.Normalizer
import java.util.Locale

/** Order-preserving browsing and search shared by media-browser and voice requests. */
object CarBrowse {
    const val SECTION_SIZE = 100
    const val DIRECT_PREFIX = 20
    const val QUEUE_SOURCE_KEY = "uk.rob.localmusic.QUEUE_SOURCE"

    /** Only infer a source for an exact, unambiguous ordered queue from older checkpoints. */
    fun inferQueueTitle(library:List<Track>,lists:List<MusicList>,ids:List<String>):String? {
        if(ids.isEmpty())return null
        val names=lists.filter{it.tracks.map(Track::uri)==ids}.map{it.name} +
            if(library.map(Track::uri)==ids)listOf("Library") else emptyList()
        return names.singleOrNull()
    }

    fun directCount(size: Int): Int =
        if (size <= SECTION_SIZE) size.coerceAtLeast(0) else DIRECT_PREFIX

    /** Keep the first 20 songs directly accessible, then use aligned numbered ranges. */
    fun sections(size: Int): List<IntRange> =
        if (size <= SECTION_SIZE) emptyList()
        else listOf(DIRECT_PREFIX until SECTION_SIZE) +
            (SECTION_SIZE until size step SECTION_SIZE).map { it until minOf(it + SECTION_SIZE, size) }

    fun section(size:Int,start:Int):IntRange? =
        sections(size).firstOrNull{it.first == start}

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
